# G5 — acceptance #7, the timed onboarding walk (S7)

**Date:** 2026-12-03 · **Environment:** the **dev rig** on `:5109` — *not* staging
(there is no staging until the deploy phase; the DoD's "on staging" re-runs there when it exists).
**Branch:** `gate-p5-spec10` · **Commits:** zero (the gate's evidence-only rule).
**Instrument:** `spikes/load/s7-onboarding.sh` (gitignored), raw log
`docs/gate/2026-12-03-g5-onboarding.log` (final run) + `…-run1.log` (first run).

## What was walked

The public path a pilot customer takes, in order, through the same HTTP doors the UI calls:

1. **Register the tenant** — `POST /api/v1/tenants` with name, slug, admin email/display name/
   password and locale. Anonymous door; no staff help, no SQL insert, no seed script.
2. **Sign in** — `POST /api/v1/auth/login` with the credentials the walk just chose.
3. **Template catalog** — `GET /api/v1/templates`, pick `fridge`.
4. **Asset from the template** — `POST /api/v1/assets` (template + name + location).
5. **Device token** — `POST /api/v1/assets/{id}/devices`; the token is returned **once**
   (43 chars, its length recorded, the value never written to the log).
6. **Threshold rule** — `POST /api/v1/devices/{id}/rules`: `above 8.5 °C`, duration 1 s, cooldown 0.
7. **First reading** — `POST /ingest/v1` with the device token, `temperature = 10.0 °C`.
8. **The pill's data** — `GET /api/v1/alerts?status=open&assetId=…` then the dashboard's own door,
   `GET /api/v1/assets/status`, whose row carries `alertId` + `severity` (that row is what the
   dashboard pill renders).

## Result — GREEN, twice

| Stage | run 1 (03:36:00Z) | run 2 (final, 03:36:28Z) |
|---|---:|---:|
| 1. register tenant | 555 ms | 406 ms |
| 2. login | 505 ms | 409 ms |
| 3. template catalog | 53 ms | 14 ms |
| 4. create asset | 48 ms | 18 ms |
| 5. device + token | 55 ms | 23 ms |
| 6. threshold rule | 106 ms | 20 ms |
| 7. first reading accepted | 274 ms | 18 ms |
| 8. alert open on the alerts door | 2,171 ms | 2,137 ms |
| 9. same alert on the dashboard snapshot | — (run 1 checked the alerts door only) | 38 ms |
| **register → pill data** | **3,777 ms** | **3,096 ms** |

The bar is **≤ 15 minutes**. Measured: **3.1 s** end-to-end, machine time, no human think-time.
Even with a person reading each screen the walk is minutes, not the bar; the only stage that is
not instant is the **rules engine** (≈ 2.1 s from accepted reading to open alert — the second
violating reading must land ≥ `duration_seconds` after the first, which is the engine's documented
semantics and the reason the walk publishes once per second while it waits).

Run 2 is the evidence run because it also asserts step 9: the snapshot row came back
`status=alert alertId=cf9260e0… severity=critical` — the same alert id the alerts door returned.
A fresh tenant's dashboard therefore receives the pill's data without any extra wiring.

## Who ran it

The agent, on the owner's "go" (the S2/S6 precedent: his instruction satisfies the owner-run
column). **Honest limitation:** this host has no browser (Chrome is not installed), so the walk was
driven through the doors, and "the pill appears" is verified as *the snapshot row the pill reads
carries the open alert*, not as a screenshot. The visual half of #7 — a human seeing the red pill on
the grid — is the owner's to confirm on his machine; the data path behind it is proven here.

## Findings (for the verdict, not retrofits)

1. **There is no tenant-create door besides public registration** (already recorded in S1). A pilot
   tenant is either the public door — proven here — or a hand-written SQL insert. A staff
   "create tenant" door is a P6 item, not a gate retrofit.
2. **Registration is instant and self-serving**: the first user of a new tenant is `tenant_admin`,
   with no email verification and no staff approval. That is the designed P1 behaviour, recorded so
   the verdict states it rather than implying an approval step exists.
3. **Nothing in the walk needed the fleet, the S6 rig, or any seed data** — a clean tenant works on
   the same database that carries ~2.1 M fleet readings, which is the realistic pilot state.
4. The onboarding path exposes **no onboarding script** in the product tree; this harness exists so
   the gate is reproducible. If a scripted onboarding is wanted for support, that is P6 scope.
