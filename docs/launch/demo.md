# The demo workspace — ids, and the run that proved it

**Created 2026-12-09 · branch `ferry-p7-spec05-demo-story` · the workspace is real and lives on the dev rig.**

The demo is not a seed: the workspace was created through the real signup door (`POST /api/v1/tenants`),
the asset and device through the same doors a customer uses, and the readings published over MQTT like a
real device's.

## The ids

| what | value | notes |
|---|---|---|
| workspace | `Nabd demo` — slug `nabd-demo` | `is_active` is the kill switch |
| tenant | `f90df3bc-4ef4-4037-890d-18db96b6a3af` | created 2026-12-09 |
| admin | `nabd-demo@nabd.test` | **does not receive mail** — see below |
| asset (latest rehearsal) | `Cold room` — `6fb455ad-21c3-42ca-940c-64223294c090` | location `Demo` |
| device (latest rehearsal) | `demo-sensor` — `e8333eff-d676-491c-94e5-e8a9d23406f6` | token shown once at mint, never stored here |
| alert (latest rehearsal) | `4c9a9185-9324-4619-a3f7-8554974386ca` | `threshold` / `warn` / `open` |

A rehearsal that ran before this record left a second `Cold room` (`6bbba17b-88d7-4911-be53-37069dd6e7e6`)
open on the dashboard. **Run the reset (below) before a live demo**, or the presenter sees two cards.

## The recorded run — 2026-12-09

```
$ ./scripts/demo-rehearsal.sh --email nabd-demo@nabd.test --password <typed>

run: asset=6fb455ad-21c3-42ca-940c-64223294c090 device=e8333eff-d676-491c-94e5-e8a9d23406f6 base=http://127.0.0.1:5109 broker=127.0.0.1:1883 run-for=310s

t (s)    marker                     expected       observed       delta
0        first reading              4.0 °C        4.00 °C       —
60       door beat                  9.5 °C        9.50 °C       —
126      peak reached               12.0 °C       12.00 °C      —
157      alert opened               t0+157         t0+157.000     0.000 s
≤217     email row                  ≤60 s after   1.93 s (sent)  —

alert    4c9a9185-9324-4619-a3f7-8554974386ca  type=threshold severity=warn status=open
alerts before t0+120: 0 (must be 0)
simulator: warmup-demo: stopped after 310 s, last seq=310
GREEN: 0 alerts before t0+120 · alert t0+157 (delta 0.000 s) · email 1.93 s (sent)
```

An earlier run of the same script the same day (before one cosmetic fix to the summary line) measured the
same facts: alert `t0+157.000`, email **2.55 s**, 0 alerts before t0+120.

`t0` is the **first reading's own timestamp** (`min(time)` in `telemetry.readings` for that device), not
the shell clock before `dotnet run` — build and MQTT connect would otherwise sit inside the ±1 s band.
`opened_at` is the firing reading's event time, which is why the delta is exactly 0.000 s; the *visible*
latency (poll interval + API round trip) is separate and was measured at **+0.474 s** on 2026-11-21
(`docs/perf/2026-11-22-p4-warmup-demo.md`).

## Run it again

```bash
set -a; source .env; set +a
dotnet run --project src/Hosts/Nabd.ProcessingHost     # terminal A
dotnet run --project src/Hosts/Nabd.ApiHost           # terminal B
./scripts/demo-rehearsal.sh --email nabd-demo@nabd.test --password <typed>
```

It needs the two hosts up (the rules engine, the consumer, the notifier). Exit 0 is green; the codes are
in the script header and in `scripts/README.md`.

**A fresh asset every run is deliberate.** The seeded cooldown is 60 minutes: a resolved alert inside it
suppresses the next crossing, and an open one deduplicates the next attempt, so the same rule cannot fire
twice within the hour. Each rehearsal therefore adds one `Cold room` to the workspace.

## The email caveat

`notifications.channel_config` was empty on this rig until 2026-12-09; every email in
`alerting.notification_log` before that was `failed: email channel is not configured`. It is now configured
with the SMTP account in `.env` (secret sealed by `Nabd.Secrets`, never printed). The rehearsal's row says
`sent`, which is the SMTP server **accepting** the message — but `nabd.test` has no MX record, so nothing
reaches a mailbox. Before the demo is narrated to anyone, the workspace admin's address must be a mailbox
the owner controls; the script will then prove delivery the same way.

**No migration seeds that row and the app has no write grant on it**, so a rebuilt rig (or any second
machine) must write it again or S2 exits 3. The command, run once from the repository root — the password
comes from `NABD_SMTP_PASS` in the environment, never from argv:

```bash
set -a; source .env; set +a
dotnet run --project src/Tools/Nabd.Secrets -- email \
  --host "$NABD_SMTP_HOST" --port "$NABD_SMTP_PORT" \
  --user "$NABD_SMTP_USER" --from "$NABD_SMTP_FROM"
```

## Reset

Not recorded yet — that is S3. The runbook is `docs/launch/demo-reset.md`, and it erases exactly the tenant
uuid above with `bash scripts/erase-tenant.sh <uuid> [dry-run|execute]`, then re-registers the same slug,
email and password. Never run the eraser against any other uuid.
