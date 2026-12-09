# The demo workspace — ids, and the run that proved it

**Created 2026-12-09, reset the same day · branch `ferry-p7-spec05-demo-story` · the workspace is real and lives
on the dev rig. The uuid below is the post-reset one; every reset creates a new tenant id (`docs/launch/demo-reset.md`).**

The demo is not a seed: the workspace was created through the real signup door (`POST /api/v1/tenants`),
the asset and device through the same doors a customer uses, and the readings published over MQTT like a
real device's.

## The ids

| what | value | notes |
|---|---|---|
| workspace | `Nabd demo` — slug `nabd-demo` | `is_active` is the kill switch |
| tenant | `056dad35-9af1-4f5d-9cd9-9cfb358b0850` | created 2026-12-09 by the reset (`f90df3bc-…` was erased) |
| admin | a real mailbox the owner controls | changed 2026-12-09 from `nabd-demo@nabd.test`, same user id — the password did not change. The address is deliberately not printed in this tracked (public) file |
| asset (latest rehearsal) | `Cold room` — `ea8fa557-d815-4566-befc-9e954992eb46` | location `Demo` |
| device (latest rehearsal) | `demo-sensor` — `fa50163b-05d7-44b5-8888-014238ab6109` | token shown once at mint, never stored here |
| alert (latest rehearsal) | `cdf00cea-e409-45e1-b350-b9120f7d7bfa` | `threshold` / `warn` / `open` |

Before the reset this tenant held the leftovers of three rehearsals — **three `Cold room` assets and five
open alerts** — because each run mints its own rule against the 60-minute cooldown. The recorded reset erased
all of it, and the workspace now holds **one asset and one open alert**. **Run the reset before a live demo**
any time more than one card is on the dashboard; the runbook is `docs/launch/demo-reset.md`.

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

**A third run (2026-12-09, the real mailbox) was red on the timing band and is kept as a finding:** the alert fired at
`t0+158.001` — one sample late, because `seq 158`'s timestamp landed **1 ms** short of the required
`t0+157.000`. The band was not widened. The mechanism is in the spec's **F8**: `opened_at` is the firing
reading's own `time`, and a heartbeat of publish jitter can cost a whole second. The email half of that run
held: `sent` **2.011 s** after the fire, one attempt, no error.

**After the reset the rehearsal ran green on the new tenant:** the alert opened on the first eligible
reading at `t0+156.999` — 1 ms *before* the nominal marker, the mirror of the 1 ms-late run above — and
the email row said `sent` 2.02 s after the fire. The full cycle, with wall-clock timings, is in
`docs/launch/demo-reset.md`.

`t0` is the **first reading's own timestamp** (`min(time)` in `telemetry.readings` for that device), not
the shell clock before `dotnet run` — build and MQTT connect would otherwise sit in the measured window.
`opened_at` is the firing reading's event time, so the delta is grid-relative, not path latency: `0.000 s`
on this run, `+1.001 s` and `−0.001 s` on the two runs that landed a sample either side of the marker, all
three correct because the engine fired on the first eligible reading (F8). The *visible* latency (poll interval + API round trip) is separate and was measured at **+0.474 s** on 2026-11-21
(`docs/perf/2026-11-22-p4-warmup-demo.md`).

## Run it again

```bash
set -a; source .env; set +a
dotnet run --project src/Hosts/Nabd.ProcessingHost     # terminal A
dotnet run --project src/Hosts/Nabd.ApiHost           # terminal B
./scripts/demo-rehearsal.sh --email '<demo mailbox>' --password <typed>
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
`sent`, which is the SMTP server **accepting** the message. Until 2026-12-09 the admin's address was
`nabd-demo@nabd.test`, which has no MX record — the row was green and the mail bounced. The address is now a
real mailbox, and the ledger reads `sent`; **the inbox is the only proof of delivery**, and only its owner can
look there. The script cannot check it and does not claim to. On 2026-12-09 the owner confirmed that one such
message reached the mailbox — one message, one day: a confirmation, not a delivery guarantee.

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

Recorded, not just described: `docs/launch/demo-reset.md` holds the six-step cycle and the run that proved it
on 2026-12-09 (erase 1 s, re-register 1 s, rehearsal 314 s, **total 5:48**). It erases exactly the tenant uuid
above with `bash scripts/erase-tenant.sh <uuid> [dry-run|execute]`, then re-registers the same slug, email and
password. Two facts that doc exists to record: the eraser **refuses** a second run, so "dry-run again to see
zeros" is not the proof (independent counts are); and each reset produces a **new uuid**, which must be
written back into this table.
