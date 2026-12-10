# Nabd — Asset Telemetry & Anomaly Detection SaaS

**One product: tell an SMB that its asset is about to fail, before it fails.**

Nabd is a modular monolith on .NET 10. A sensor publishes readings over MQTT; every reading is stored and
checked against the limits a user set; a rule that stays out of range for a window raises **one** alert, not
one per reading, and the alert reaches the dashboard and an inbox. Ten sealed "rooms" (Identity, Assets,
Ingestion, TelemetryStore, Rules, Alerting, Notifications, Realtime, Admin, Feedback) are enforced by
architecture tests, so a wall breach fails the build. Postgres + TimescaleDB store the history, EMQX carries the readings, and a
small simulator plays a real device.

![The overview — one asset, its latest reading and its state](src/Web/Nabd.Web/public/guide/01-overview.png)

## Where it stands

**Built through P7, not deployed.** P0–P6 shipped; P7 prepared the launch kit. There is **no host, DNS, TLS or
production database** — the whole thing runs on the owner's dev rig on localhost. Nothing is posted, nobody
was contacted, and no customer data exists.

| Proof (2026-12-10) | Result |
|---|---|
| .NET suites (`dotnet test Nabd.slnx`) | **518/518** — Hello 3 · Arch 20 · Isolation 495 |
| Web suite (`npm test`) | **432/432** |
| A real signup → login → erase through the API | 200 / 200 / erased, independent recount 0 |
| The demo vertical over real brokers | alert at `t0+156.999`, e-mail `sent` 2.02 s (2026-12-09) |

The full page, including what is cited rather than re-run: **[docs/acceptance/mvp.md](docs/acceptance/mvp.md)**.

## What it does, end to end

`/signup` → workspace → add an asset → mint a device token → the device publishes readings → the rule watches
a window (60 s in the demo) → one alert for the episode → dashboard + e-mail/Telegram → history → export or
erase the workspace. The demo script walks that path in **2:25–2:47** of narration:
[docs/launch/demo-script.md](docs/launch/demo-script.md). The recording checklist is
[docs/launch/demo-shot-list.md](docs/launch/demo-shot-list.md).

## Run it

Needs Docker, .NET 10 SDK and Node 24. The rig is lean: Postgres by default, brokers behind profiles.

```bash
cp .env.example .env                          # fill the dev secrets; never commit .env
docker compose -f docker-compose.dev.yml --env-file .env --profile mqtt up -d
bash db/migrations/_apply.sh                  # schema, in order, idempotent

set -a; source .env; set +a
dotnet run --project src/Hosts/Nabd.ApiHost          # http://127.0.0.1:5109
dotnet run --project src/Hosts/Nabd.ProcessingHost   # the worker: ingest → rules → alerts → mail

(cd src/Web/Nabd.Web && npm install && npm start)     # http://127.0.0.1:4200
```

The web app proxies `/api` and `/hubs` to `127.0.0.1:5109` (`src/Web/Nabd.Web/proxy.conf.json`). Apply the DB
roles once with `bash scripts/db-roles.sh` after sourcing `.env`, then run the demo with
`./scripts/demo-rehearsal.sh --email '<demo mailbox>' --password <typed>`. The reset is
[docs/launch/demo-reset.md](docs/launch/demo-reset.md) (5:48 total).

## What is deliberately not built

- **A deployment.** No staging or production VM, no images, no reverse proxy. G3 (the launch gate) is red.
- **Legal entity data.** `terms.html` and `privacy.html` still carry `[ADDRESS]`, `[EMAIL]`, `[JURISDICTION]`.
- **The launch itself.** The three group channels are TBD, Day 1 is unset, and nothing has been posted.
- **Billing, V1 features, a public demo.** V1 is meant to be chosen from launch data; there is none yet.
- **Hardware.** The "device" is `src/Tools/Nabd.Simulator`; no physical sensor has been connected.

The gate, with each item's evidence and its state today: [docs/launch/README.md](docs/launch/README.md).

## Layout

```
src/Hosts/          API Host (ASP.NET Core) · Processing Host (worker)
src/Modules/<Room>/ <Room> (implementation) + <Room>.Contracts (the only wall door)
src/Web/Nabd.Web/   Angular app (the dashboard)
src/LandingWeb/     the landing page + tour shots
src/SharedKernel/   integration events + Result
src/Tools/          simulator — a real device, never a shortcut
tests/              ArchTests (room walls) · HelloModule (P0 DoD) · IsolationSuite (RLS + erasure + funnel)
db/migrations/      schema as code, applied by _apply.sh (0001 … 0047)
scripts/            owner scripts: roles, erasure/export, demo reset + rehearsal, launch funnel
docs/               acceptance · launch kit · runbook · setup
plan/               the Blueprint (13 files) — local only, gitignored
phases/             per-phase field manuals — local only, gitignored
```

## Start here

- **Acceptance:** [docs/acceptance/mvp.md](docs/acceptance/mvp.md) — what is proven, with dates.
- **Setup:** [docs/dev/SETUP.md](docs/dev/SETUP.md) · **working rules:** [CONTRIBUTING.md](CONTRIBUTING.md)
- **Launch kit:** [docs/launch/](docs/launch/) — gate, channels, outreach kit, plan, log, demo.
