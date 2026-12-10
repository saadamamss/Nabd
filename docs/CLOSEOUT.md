# Close-out — what was built, what it proved, and how to resume

**Written 2026-12-10.** Repository `main` = `d6e2a7b` plus the close-out commits. **Status: the build is
complete through P7; the launch has not started.** This is the project-level summary for whoever picks it up
next — including the owner after months away. The run-level detail is [acceptance/mvp.md](acceptance/mvp.md);
the launch gate is [launch/README.md](launch/README.md).

## What it is

A multi-tenant SaaS for small businesses: a sensor publishes readings, the product stores every one, checks
them against limits the user set, and raises **one** alert when the asset stays out of range for a window —
then pushes it to the dashboard and an inbox. The build is a modular monolith in .NET 10 with Postgres +
TimescaleDB, EMQX for MQTT, an Angular dashboard, and a simulator that behaves like a real device. It runs on
one laptop; it is not deployed anywhere.

## Ten rooms, one wall

The Blueprint's nine rooms (`plan/03 §3`) plus **Feedback**, added in P5 as its own `feedback` schema.

| Room | Owns | The line it must not cross |
|---|---|---|
| Identity & Tenancy | tenants, users, roles, sessions | one email = one account; tenant rows are RLS-scoped |
| Assets | assets, devices, templates, rule presets | a token is minted once and revocable |
| Ingestion | ingest sessions, validation | the MQTT ear and the HTTP door feed the same pipeline |
| TelemetryStore | readings, aggregates, `device_status` | raw rows are append-only; long-range reads use caggs |
| Rules | rule definitions, evaluation state | a crossing needs the full window, not one sample |
| Alerting | alerts, events, notification log | one alert per episode, not per reading |
| Notifications | channels, ar/en templates | a missing channel is a recorded failure, not silence |
| Realtime | hub connections | pushes hints; it owns no business data |
| Admin (Platform) | nothing — contract views only | reads usage; it never reaches into another schema |
| Feedback | `feedback.messages` | one field, rate-limited, insert-only for the app role |

The wall is four rules (`plan/03 §3`): the only public door is `*.Contracts`; each room owns its schema and
there are no cross-schema joins; rooms talk by events, with injected contracts only where sync is
unavoidable; hosts wire, they do not decide. `tests/Nabd.ArchTests` fails the build on a breach — the three
room facts plus the rollback-discipline pin. That test suite is the reason the shape survived seven phases of
feature work.

## Measured, with dates

The point of this table is that it keeps the reds next to the greens. A number without a date and a source is
an opinion.

| Date | What | Number | Verdict | Source |
|---|---|---|---|---|
| 2026-11-15 | first P3 sustained run | **136 stored rows/s** vs 2,000; 92.7 % lost at the broker | **NOT MET** (14.7× gap) | `docs/perf/2026-11-15-p3-sustained.md` |
| 2026-11-17 | NFR-01 referee, after the pipeline fix | **2,000.2 rows/s × 600 s**, 100.0000 % delivery, zero loss | **MET** (run 1 at 1,998.5 was honestly failed) | `docs/perf/2026-11-17-p4-sustained/` |
| 2026-11-28 | NFR-01 again, with the drainer | **2,000.2 rows/s**, 100.0000 %, zero loss | **MET** | `docs/perf/2026-11-28-p4-spec13-sustained/` |
| 2026-11-21 | demo vertical latency | alert visible **+0.474 s** after the marker; e-mail row **+4.33 s** after the fire | within the 5 s bar | `docs/perf/2026-11-22-p4-warmup-demo.md` |
| 2026-12-02 | P5 gate, dashboard snapshot | p95 **29 ms** under a live fleet | **MET** (< 2 s) | `docs/perf/2026-12-02-p5-g6-p95.md` |
| 2026-12-02 | P5 gate, same-tenant history | p95 **28.8 s** for the tenant that is writing (197 ms for a reader) | **NOT MET** (< 2 s) | same file |
| 2026-12-04 | P6 fix, history on a 1.72 M-row tail | p95 **164 ms**, 0 failures (clean rig) | fixed; spec closed | `phases/P6/01-history-read-path.md` (local) |
| 2026-12-04 | re-measure under a concurrent storm | p95 **~30 s**, 243 failures; documented residual-load confound, clean control 56–58 ms | **still degrades under storm** | `docs/perf/2026-12-04-p6-s1-s2-history-tail.md` |
| 2026-12-05 | connection budget, 15-reader storm | **0 × `53300`** after the 10-per-pool cap | **MET** | `phases/P6/02-connection-budget.md` (local) |
| 2026-12-04 | backup → fresh container → smoke | **PASS** 46 migrations, 9,705,538 readings, 0-byte restore log | rehearsal only | `docs/runbook/backup-restore.md` |
| 2026-12-08 | erasure, one real tenant | **9,189,402 rows** in 1 m 31 s; independent recount 0/19 | **MET** | `phases/P7/04…` (local) |
| 2026-12-08 | export | **518,389 readings**, 9 files, **1.96 s** | **MET** | same (local) |
| 2026-12-09 | demo rehearsal | alert at **`t0+156.999`**, e-mail `sent` **2.02 s** later; reset **5:48** | **MET** | `docs/launch/demo.md`, `demo-reset.md` |
| 2026-12-10 | acceptance run | **518/518** .NET (Hello 3 · Arch 20 · Isolation 495), **432/432** web, real signup → erase | **MET** | [acceptance/mvp.md](acceptance/mvp.md) |
| 2026-12-10 | launch funnel | 7 workspaces (6 real + demo), 4 activated **57.1 %**, 4 within 60 min | snapshot | `scripts/launch-funnel.sql`; `phases/P7/06…` (local) |

Two things in that table must not be smoothed away: the **history read path still degrades under a
concurrent sustained storm**, and the erasure/export evidence lives only in the local field manual. Both are
stated on the acceptance page too.

## Decisions worth keeping

- **ADR-001 — modular monolith with a room per module.** One person plus agents; compiler-enforced walls;
  rooms can graduate to services later if load ever asks. No microservices.
- **ADR-003 — Postgres + TimescaleDB.** Relational state and time series in one system, with RLS. The
  falsification criterion was written down and is still the right one.
- **ADR-004/007 — EMQX and one VM at MVP.** No Kubernetes. The RabbitMQ question was settled by a spike:
  it serves only the HTTP path, and the MQTT path reads straight from the broker.
- **ADR-008 — Angular**, the owner's 2026-11-22 amendment; final. **ADR-009 — JWT + device tokens**, SSO
  deferred.
- **Owner rulings that shaped the product:** self-serve `/signup` (not a mailto); 10 signups/hour per IP;
  **pricing on request, no number published**; no deployment (2026-12-05); the three group channels stay TBD
  until launch; **no V1 features before launch data**.
- **Process:** one slice = one room (or one document) with its tests first; the architecture tests are a
  build breakage, never a test to relax; field manuals in `phases/` are local; memory is local-only; the owner
  reviews every slice; a push needs his word; a ceiling crossed is declared in the commit.
- **Honesty as a mechanism:** reds are recorded next to greens (P3's 136/s, P5's 28.8 s, three launch-gate
  reds that the spec had counted as two). The build is more credible because of those rows, not despite them.

## Honest limits

- **Not deployed.** No host, DNS, TLS, reverse proxy, images or production database. The rig is localhost.
- **The launch gate is red:** G3 (no staging, costs not measured), the legal entity placeholders
  (`[ADDRESS]`, `[EMAIL]`, `[JURISDICTION]`), and no host. The three channels are TBD and Day 1 is unset.
- **Nothing was posted or sent to a prospect.** No customer data exists; the workspaces are the owner's and
  the demo's.
- **Capacity is a bench result, not a production promise.** NFR-01 is met at the official 2k profile on one
  box; the read path under a concurrent storm is still slow; EMQX and Postgres are single-node, no HA.
- **Backups are a rehearsal, not disaster recovery.** No schedule, off-site copy, encryption or retention.
- **The device is a simulator.** No hardware has been connected.
- **No billing, no V1 features, no public demo, no analytics.**
- **The evidence is split:** tracked docs + tests in the repository; field manuals, memory and backup dumps
  are local and gitignored. A fresh clone cannot see the latter.

## How to resume

1. Read, in order: `README.md` → `docs/acceptance/mvp.md` → `docs/launch/README.md` (the gate) →
   `CONTRIBUTING.md` → `.opencode/MEMORY.md` (local; the resume point and the last 139 lessons).
2. Bring the rig up: compose (`--profile mqtt`), `db/migrations/_apply.sh`, `scripts/db-roles.sh`, API,
   ProcessingHost, web — exact commands are in the README.
3. If the next move is **launch**: make the gate's three reds green (staging + costs, legal entity data, a
   host), then set Day 1 and the three group URLs. The acquisition plan computes the eight weeks from Day 1.
4. If the next move is **not launch**: the Blueprint's pivot options are in `plan/01 §7.4`, and the traction
   gate is week 12 post-launch. Do not add V1 features before that data exists.
5. If the next move is **deploy anyway**: the missing artifacts are Dockerfiles for the two hosts and the web
   app, a reverse proxy, a Timescale image with a volume, a release step for migrations/roles, and secrets in
   the platform's variables. None of it is written.
6. If the next move is **showing it**: run the reset (`docs/launch/demo-reset.md`, 5:48), then record from
   `docs/launch/demo-shot-list.md`. The script is 2:25–2:47 of narration.

The shortest true sentence about this project: **it is built and proven on one machine, and it has not met a
customer.** The next honest step is not more code.
