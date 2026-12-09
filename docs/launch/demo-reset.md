# The demo reset — half a minute to erase, under six to prove it started again

**Written and recorded 2026-12-09 (P7 spec 05 S3) · workspace `nabd-demo`· the uuid changes on every reset, so
read the current one from `docs/launch/demo.md`.**

The reset returns the demo workspace to its starting state: erase the tenant, re-register the **same** slug,
email and password, and prove the story still runs. It exists because every rehearsal leaves its `Cold room`
(and its open alert) behind — the seeded 60-minute cooldown makes a fresh asset necessary — so a demo that is
not reset starts on a dashboard of leftovers rather than the one card the narration describes.

## Guard

The uuid must be the one in `docs/launch/demo.md`. Never run the eraser against another tenant. The eraser
refuses a missing or unknown uuid, and refuses to run twice — that refusal is the guard, and the reason the
"dry-run again to see zeros" step cannot be the proof (see F9 and step 4).

## The cycle (six steps, in order)

1. **Stop the simulator** if it is still publishing (Ctrl-C in its terminal, or the run has ended).
2. **Dry run** — read the counts; they must be non-zero:

   ```bash
   bash scripts/erase-tenant.sh <uuid>
   ```

3. **Erase** — one transaction, the whole file or none. The final NOTICE re-counts every listed table inside
   the same transaction:

   ```bash
   bash scripts/erase-tenant.sh <uuid> execute
   ```

   Expected tail: `ERASED — 1148 row(s) deleted; every listed table and both cagg stores verified at 0`.

4. **Verify independently** — the eraser now refuses this uuid ("no tenant … already erased"), which is the
   correct guard, so a second dry run is not available and is not the proof. Count the tenant-bearing tables
   directly:

   ```bash
   docker exec nabd-postgres psql -U nabd -d nabd -Atc "
   select 'readings', count(*) from telemetry.readings where tenant_id='<uuid>'
   union all select 'alerts', count(*) from alerting.alerts where tenant_id='<uuid>'
   union all select 'users', count(*) from identity.users where tenant_id='<uuid>'
   union all select 'tenants', count(*) from identity.tenants where id='<uuid>';"
   ```

   Every line must read `0`. (`scripts/erase-tenant.sql` is the authoritative table list; the four above are
   the ones a stranger would look at.)

5. **Re-register through the real door** — same slug, email and password, so the credentials do not change;
   the tenant uuid always does. Record the new ids in `docs/launch/demo.md`.

   ```bash
   curl -sS -X POST http://127.0.0.1:5109/api/v1/tenants \
     -H 'content-type: application/json' \
     -d '{"name":"Nabd demo","slug":"nabd-demo","adminEmail":"<demo mailbox>",
          "adminDisplayName":"Demo","adminPassword":"<typed>","adminLocale":"en"}'
   ```

6. **Prove the story still runs** — the rehearsal creates its own asset and device and must exit 0:

   ```bash
   ./scripts/demo-rehearsal.sh --email '<demo mailbox>' --password <typed>
   ```

## The recorded cycle — 2026-12-09

| step | wall clock | result |
|---|---|---|
| dry run | 0 s | 1,148 rows would be deleted: 1,100 readings, 4 device_status, 6 notification_log, 6 alert_events, 6 alerts, 8 rules, 4 credential-log, 4 devices, 4 assets, 1 user_role, 1 user, 4 tokens, 1 tenant |
| erase | **1 s** | `ERASED — 1148 row(s) deleted`; both cagg stores at 0 |
| verify | +19 s (independent) | `0` in readings, device_status, alerts, notification_log, alert_events, rules, devices, assets, users, tenants |
| re-register | **1 s** | new tenant `056dad35-9af1-4f5d-9cd9-9cfb358b0850`, admin `667cd5bf-bb4e-4054-a268-8ef8e11a0a92`; same slug/email/password |
| rehearsal | **314 s** | exit **0**, GREEN — see below |
| **total** | **348 s = 5:48** | under the 10-minute bar |

The rehearsal after the reset:

```
t (s)    marker                     expected       observed       delta
0        first reading              4.0 °C        4.00 °C       —
60       door beat                  9.5 °C        9.50 °C       —
126      peak reached               12.0 °C       12.00 °C      —
157      alert opened               first eligible t0+156.999     -0.001 s (info)
≤217     email row                  ≤60 s after   2.02 s (sent) —

invariant: opened_at 2026-12-09 05:51:22.060 = first reading >= violating_since+60s 2026-12-09 05:51:22.060
alerts before t0+120: 0 (must be 0)
GREEN: 0 alerts before t0+120 · alert on the first eligible reading (delta -0.001 s) · email 2.02 s (sent)
```

The delta is **−0.001 s** here and was **+1.001 s** on the pre-reset red run: both are the same behaviour, the
engine firing on the first legal reading, with the nominal `t0+157` marker falling between two samples. The
invariant — `opened_at = first reading ≥ violating_since + 60 s` — held in both. The band was replaced, not
widened (spec 05 F8); the rehearsal's verdict now comes from the invariant.

## What the cycle proves, and what it does not

- **Proves:** the erasure is complete in every tenant-bearing table, the real signup door re-creates a working
  workspace, and the story reaches its alert and its email row from zero.
- **Does not prove:** that the email reaches an inbox — SMTP acceptance only (`docs/launch/demo.md`).
- **Does not reset:** the signup limiter. It is in memory, **10 attempts/hour/IP**; a reset that answers `429`
  waits out the window instead of retrying. Restarting ApiHost clears it, but that is a rig operation, not a
  reset step.

## F9 — the step this doc had to replace

The spec's S3 sequence said "dry-run again (all zeros)". `scripts/erase-tenant.sql` refuses an unknown tenant
by design ("no tenant … already erased, or a wrong id"), so that step raises instead of printing zeros. The
proof is the execute transaction's own re-count plus independent per-table counts (step 4). Recorded in spec
05 as **F9**; no code changed.
