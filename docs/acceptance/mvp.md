# MVP acceptance — what is proven, and how

**Run 2026-12-10 on the dev rig, `main` = `d6e2a7b`.** This page is the project's "it works" certificate: one
place that separates **what was run today**, **what was recorded earlier**, and **what only the owner can
check**. It is not a deployment claim — there is no host, no TLS and no domain (see *Limits*).

Environment: .NET **10.0.403** · Node **24.15.0** · Docker **29.9.2** · Postgres + EMQX + RabbitMQ from
`docker-compose.dev.yml`, all on localhost. No cloud resource was used.

## Run today — 2026-12-10

| # | check | command | result |
|---|---|---|---|
| 1 | build | `dotnet build Nabd.slnx` | **succeeded**, 0 warnings, 0 errors (26.45 s) |
| 2 | web suite | `npm test -- --watch=false` (in `src/Web/Nabd.Web`) | **432/432 passed** (32.59 s) |
| 3 | .NET suite | `dotnet test Nabd.slnx` | **518/518 passed**, 0 failed, 0 skipped, exit 0 — Hello 3, Arch 20, Isolation 495 (isolation 7 m 55 s) |
| 4 | public signup | `POST /api/v1/tenants` | **HTTP 200** — tenant `db1210ab-aaf8-49f2-af7d-8430c9c4522d`, admin `490cca40-4d76-4645-920b-d75343aa9d3b` |
| 5 | login | `POST /api/v1/auth/login` | **HTTP 200**, access token issued for that admin |
| 6 | authenticated read | `GET /api/v1/tenants/db1210ab…` + Bearer | **HTTP 200** — `{"tenantId":"…","name":"Acceptance Probe","isActive":true}` |
| 7 | erase, dry run | `bash scripts/erase-tenant.sh db1210ab… ` | `DRY RUN — 3 row(s) would be deleted; nothing was changed` |
| 8 | erase, execute | `bash scripts/erase-tenant.sh db1210ab… execute` | `ERASED — 3 row(s) deleted; every listed table and both cagg stores verified at 0` |
| 9 | independent recount | `psql … WHERE tenant_id = 'db1210ab…'` | **`tenants=0` · `users=0`** |
| 10 | host liveness | `GET /health/live`, `/health/ready` | **HTTP 200 / 200** (API started from `.env`, then stopped) |

Steps 4–6 are the same public door the demo workspace used (`POST /api/v1/tenants`), not a seed. The probe
tenant existed for about a minute and was then erased; the rig is back to its prior state. The signup used a
reserved `@example.test` address, so no mail was sent.

## Recorded earlier — not re-run today

| evidence | date | number | source |
|---|---|---|---|
| demo rehearsal: ingest → rule → alert → e-mail | 2026-12-09 | alert on the first eligible reading at **`t0+156.999`**; e-mail row **`sent` 2.02 s** after the fire | `docs/launch/demo.md`, `docs/launch/demo-environment.md` |
| demo reset: erase, re-register, rehearse | 2026-12-09 | erase **1 s** · re-register **1 s** · rehearsal **314 s** · total **5:48** | `docs/launch/demo-reset.md` |
| erasure at scale | 2026-12-08 | one real tenant, **9,189,402 rows** in **1 m 31 s**, independent recount **0/19** | local `phases/P7/04…` evidence (field manual, not tracked) |
| export | 2026-12-08 | **518,389 readings**, 9 files, **1.96 s** | local `phases/P7/04…` evidence (field manual, not tracked) |
| launch funnel | 2026-12-10 00:42 EET | 7 workspaces (6 real + demo), 4 activated **57.1 %**, 4 within 60 min **57.1 %**, real p50 **0 min** / p95 29.7 / max 33, demo p50 2.7, uuid `found` | `scripts/launch-funnel.sql`; local `phases/P7/06…` §S6-evidence |

The rehearsal is the whole vertical over the real brokers: a fresh asset and device, readings published over
MQTT, the rule firing, an alert row, and a notification row. Today's suites prove the same vertical
in-process; the rehearsal is the one that ran it through EMQX.

## Only the owner can check

- **The browser walkthrough** — the web suite proves components, not a live click-through on his screen.
- **The alert e-mail** — the 2026-12-09 rehearsal sent one; seeing it in the inbox is his step.
- **Telegram delivery** — configured, but not exercised in this run.
- **The demo itself** — `docs/launch/demo-script.md` is read to a person; that has not happened.

## Limits, stated not hidden

- **Not deployed.** No host, DNS, TLS, reverse proxy, or managed database. The rig is localhost only.
- **G3 is red.** No staging environment, and costs have not been measured against the `< $70/mo` bar.
- **The legal pages still carry `[ADDRESS]`, `[EMAIL]`, `[JURISDICTION]`** — gate item 3, red.
- **The three group channels are TBD** (owner's ruling) and **Day 1 is unset**; nothing has been posted.
- **The funnel is a snapshot.** It counts rows that exist at that instant; an erased tenant disappears from it.
- **The "device" is the simulator.** No physical sensor has been connected.
- The big erasure/export numbers above live in a gitignored field manual; they are recorded here because the
  tracked tree has no copy of that evidence.

## Reproduce

```bash
set -a; source .env; set +a                     # dev secrets; never commit .env

dotnet build Nabd.slnx
dotnet test Nabd.slnx                           # 518 facts; ~8 min, needs Docker
(cd src/Web/Nabd.Web && npm test -- --watch=false)   # 432

# the public door (API running on 127.0.0.1:5109)
curl -X POST http://127.0.0.1:5109/api/v1/tenants -H 'Content-Type: application/json' \
  -d '{"name":"Probe","slug":"probe-1","adminEmail":"probe@example.test","adminDisplayName":"Probe",
       "adminPassword":"<strong>","adminLocale":"en"}'
curl -X POST http://127.0.0.1:5109/api/v1/auth/login -H 'Content-Type: application/json' \
  -d '{"email":"probe@example.test","password":"<strong>"}'

bash scripts/erase-tenant.sh <tenant-uuid> execute   # dry run first
bash scripts/launch-funnel.sh <demo-tenant-uuid>
```
