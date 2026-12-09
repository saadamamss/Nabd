# Channels — where the first 20 signups come from

**Written 2026-12-09 (P7 spec 06 S1) · the four types and their cadence are `plan/01 §7.6`'s; the groups and
URLs are the owner's to name (D1). Nothing here has been posted.**

The gate (`plan/01 §7.4`) counts 20 signups, 40 % activated, 25 % intent and 2 paying. This file is the weekly
work that creates the first of those numbers: four channel types, each with its cadence, what to post and the
rules that keep a post honest. The calendar is `acquisition-plan.md` (S3, later on this branch), the words are
`outreach-kit.md` (S2), and the contacts live in the local log (S4).

## The four types

| type | where | who is there | weekly cadence | what to post | rules and fallback |
|---|---|---|---|---|---|
| **Direct outreach** | his own contacts — WhatsApp, phone, LinkedIn, walk-ins; no URL | cold-storage owners and operators in the chosen vertical | **25–50 targeted contacts** | the first message (S2), then one rung of the reply ladder per reply; after a reply, the one-pager and then the `/how-it-works` guide; offer the free Design Partner POC, not just a demo link (`§7.6` note) | one message per contact; one nudge after 3 days, then stop; log every contact (S4). Fallback: no reply is a logged "no", not a second channel |
| **Industry / SMB group posts** | `URL — his to fill` (≥ 3 groups) | group members: owners, operators, technicians | **2 posts** | the `warmup-demo` story told from `demo-script.md`, with one link: `/signup?lang=ar` | Arabic first; read the group's promotion rules **before** the first post; never the same text twice in a week. Fallback: a removed post is answered by a DM to the admin or a comment in a relevant thread — never a repost |
| **Referral asks** | his list of equipment suppliers and maintenance contractors; no URL | people already inside cold rooms every week | **3 conversations** | ask for one introduction to an operator; after they agree, the one-pager | no mass forward; never name a referred customer publicly; log the ask. Fallback: a "no" is logged and not asked again that quarter |
| **Landing + short demo video (AR)** | the landing page (`src/LandingWeb/`) and `/signup?lang=ar`; **no host today** (ruling 2026-12-05), so prepared, not live | visitors sent by the other three; **unmeasurable today** — no analytics, no counter, no log analysis | **continuous** | the landing copy (spec 02) and the three-minute demo; one call to action | one CTA only, no second landing, no UTM or shortener; claims only from `claims.md` |

## The one CTA

`/signup?lang=ar` — the landing's CTA contract (spec 01 D2): the URL carries the language because another
origin cannot share storage. Every post's one link is this route on whatever host the launch gate turns green.
No second destination, no shortener, no tracking parameter.

## Rules (every channel)

1. **Arabic first.** The Arabic draft is the post; the English source sits above it for review, not for
   publishing. Both are marked *awaiting the owner's edit* until he edits them.
2. **One CTA.** One link per post, and it is `/signup?lang=ar`.
3. **A sentence without an `evidence` row in `claims.md` is not posted.** `draft-ar` is English-only and
   unpublishable in Arabic; `pending` and `retired` are forbidden everywhere. In particular the retired
   `c-simulator` sentence must never appear (owner's ruling, 2026-12-06) — the demo story is a story, not a
   claim that the simulator is a product surface.
4. **No customer name, logo or number without written permission.** No customer counts at all.
5. **Read each group's promotion rules before the first post.** A group that forbids promotion is not a
   channel; it is a group.
6. **Never the same text twice in a week.** Two posts a week are two different posts.
7. **A removed post is answered by the fallback** — a DM to the admin, or a comment in a relevant thread —
   never by reposting the same text.
8. **Nothing is posted or sent by the agent.** The first post is his hand, behind the launch gate
   (`README.md`, S5) and his word.

## What is his to fill

The three group channels, their URLs and their rules. No group, URL or audience number is invented here.

| # | group (his to name) | URL | promotion rule (read before posting) | fallback (admin / thread) |
|---|---|---|---|---|
| 1 | — | — | — | — |
| 2 | — | — | — | — |
| 3 | — | — | — | — |

## Today's honest state

- **No host exists** (ruling 2026-12-05), so no post can carry a working link yet; this file is preparation.
- The demo workspace lives on the dev rig (`docs/launch/demo.md`), not at a public address.
- The `/how-it-works` guide is public on `main` (spec 03, PR #27): a direct message may carry it once a host
  exists; it is not a group-post destination, because a post's one link is the CTA.
- Visitors cannot be counted; signups are the top of the funnel we can see, and the funnel query (S6) says so.

## What this file is not

No scheduler, no paid placement, no influencer, no audience-size estimate, no customer count, no second CTA.
Posting waits on the launch gate and his word.
