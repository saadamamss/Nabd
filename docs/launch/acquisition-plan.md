# The acquisition plan — eight weeks from Day 1

**Written 2026-12-10 (P7 spec 06 S3) · the cadence and the gate are `plan/01 §7.4` and `§7.6`'s; the dates are
computed from an anchor the owner sets, not fixed here (D8). Day 1 is unset: G3 is not green and no host exists
(ruling 2026-12-05). Nothing here has been scheduled, posted or sent.**

This is the calendar half of the weekly work in `channels.md`: what happens in each of the eight weeks, how many
contacts and posts it expects, and the one question the week answers. The words are `outreach-kit.md`, the
contacts live in the local log (S4), and the gate is `README.md` (S5).

## The anchor rule

**Day 1 is the first post day the owner sets** — not a date picked off a calendar today. Week *n* runs from
`Day 1 + 7(n−1)` to `Day 1 + 7n − 1`, so moving the anchor is one edit, not eight. A launch date before G3 is
green would be a claim with no evidence behind it, which is why the table has formulas and not dates.

## The eight weeks

Contacts are targeted direct outreach (WhatsApp, phone, LinkedIn, walk-ins); posts are in the three groups from
`channels.md`; referrals are conversations with suppliers and maintenance contractors. The weekly numbers are
`plan/01 §7.6`'s cadence, not a promise of results.

| week | dates | contacts | posts | referrals | the week's one question |
|---|---|---|---|---|---|
| 1 | `Day 1 + 0` → `Day 1 + 6` | 25–50 | 2 (different text) | 3 | Does the first message survive a stranger's read — which sentence earns a reply, which earns silence? |
| 2 | `Day 1 + 7` → `Day 1 + 13` | 25–50 | 2 | 3 | Do owners describe the night-shift problem in their own words, or is that only our story? |
| 3 | `Day 1 + 14` → `Day 1 + 20` | 25–50 | 2 | 3 | Is the landing's one CTA understood without a call — where do visitors stop? |
| 4 | `Day 1 + 21` → `Day 1 + 27` | 25–50 | 2 | 3 | Do signups reach a first alert unaided, or does activation need a hand? |
| 5 | `Day 1 + 28` → `Day 1 + 34` | 25–50 | 2 | 3 | Is the price question asked before the demo is offered, or only after? |
| 6 | `Day 1 + 35` → `Day 1 + 41` | 25–50 | 2 | 3 | Do referrals arrive warm enough to skip the first nudge? |
| 7 | `Day 1 + 42` → `Day 1 + 48` | 25–50 | 2 | 3 | Which channel produced a conversation that could become a pilot? |
| 8 | `Day 1 + 49` → `Day 1 + 55` | 25–50 | 2 | 3 | Which gate number is short, and which wedge, price or buyer story would move it? |

**The one worked anchor, *planned* — not a commitment.** If Day 1 were Monday 2027-01-04, week 1 would be
4–10 January, week 4 would be 25–31 January, and week 8 would be 22–28 February 2027. The owner moves the anchor
to the Monday after G3 is green and the host is live; the eight rows keep their shape.

## What is measured, what is assumed

Two of the gate's four numbers are in the database, two are in the local log, and one input — visitors — is not
measured at all. The plan says which is which so a weekly review does not quietly treat an assumption as a
reading.

| quantity | source | status |
|---|---|---|
| signups | `identity.tenants.created_at` via `scripts/launch-funnel.sql` (S6) | measured; an erased tenant disappears, so it is a snapshot of existing workspaces |
| activated (first alert) | the first `alerting.alerts.opened_at` per tenant, same query | measured; demo and real split by the demo tenant's uuid, which changes on every reset |
| contacts · posts · referrals · replies · intent · paying | the local log (S4: `outreach-log.md` template, real rows in `*.local.md`) | measured by the owner; never from memory |
| visitors · response rate | nothing today — no analytics, no counter, no log analysis | **assumed**: 5–10 % positive response to direct outreach (`plan/01 §7.6`, explicitly "not a fact") |

The 5–10 % assumption becomes a real number after **two weeks** of the local log: replace it with the log's own
reply rate, and replace the 25–50 weekly contacts with what the week actually afforded. Until then, 200–400
targeted contacts over eight weeks is the planning figure the assumption implies, not a forecast.

## The gate (verbatim, `plan/01 §7.4`)

Within **60 days of public launch**, look at:

| Signal | Keep going if | Pivot caution if |
|---|---|---|
| Signups (trial starts) | ≥ 20 | < 10 → marketing story or landing is the problem |
| Activated (first alert received; track *demo* = simulator-fed and *real* = own sensor separately) | ≥ 40% of signups | < 20% → onboarding is too hard |
| Trial expressed purchase intent / ask for pricing | ≥ 25% | < 10% → value story unclear |
| Paying customers | ≥ 2 | 0 after 90 days → revisit ICP + pricing (D10) |

**Pivot rule (quoted):** *"change the marketing wedge (e.g. cold → generators), change pricing, or change the
buyer story — **not** a architecture rewrite (the generic model keeps a pivot cheap)."*

The table and the pivot sentence are copied as written in the Blueprint, spacing included; a quote that is
tidied is no longer a quote.

## The review loop

- **End of week 4:** read the log and the funnel query together, answer week 4's question, and replace the
  assumed response rate with the measured one. No pivot decision yet — the gate is a 60-day read.
- **End of week 8 / day 60:** count the four gate signals and take one decision — keep, adjust the wedge,
  adjust pricing, or adjust the buyer story. Write it down in the log's `decision` row (S4).
- **Every week:** one question, one answer, one next step. A week with no answer is a week the plan did not
  run; it is not evidence of a bad channel.

## Before week 1 — the self-check

All of these must be true before the anchor is set. Each names the file that proves it, and none is true today
where marked.

1. **G3 green.** The launch gate in `README.md` (S5) is green — not a promise, a checked state.
2. **The channels are named.** `channels.md` has ≥ 3 group URLs and their promotion rules in his hand (S1).
3. **The words are publishable.** `outreach-kit.md` uses only `evidence` rows from `claims.md` (S2, D9); the
   Arabic is edited by the owner, not by the agent.
4. **The host is live.** The landing and `/signup?lang=ar` answer on a public address; the CTA is the one link.
5. **The legal placeholders are gone.** Terms/privacy carry the real entity data, not `[ADDRESS]`/`[EMAIL]`/
   `[JURISDICTION]` (spec 04).
6. **The log is local.** The tracked `outreach-log.md` is a template; the real rows are in a gitignored
   `*.local.md` (S4, D7).
7. **The funnel query runs.** `scripts/launch-funnel.sql` reports signups and activations as the owner (S6).
8. **His word.** Nothing is posted or sent by the agent; week 1 starts on his hand.

**Today:** G3 is not green, no host exists, the group table is blank, and the legal placeholders remain. The
plan is written and waiting; week 1 has not started.

## What this file is not

No CRM, no contact data (S4), no messages (S2), no ad spend or paid placement (D6), no fixed launch date, no
audience-size estimate, and no promise that the cadence produces the gate's numbers.
