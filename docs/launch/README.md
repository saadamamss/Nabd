# Launch copy

| file | what it is |
|---|---|
| `claims.md` | the approved claims ledger; every public sentence needs a publishable row |
| `one-pager-en.md` | the English sales sheet; the source of truth |
| `one-pager-ar.md` | the Arabic worksheet; the owner edits it before it is printed |
| `outreach-kit.md` | the first message, the nudge, and the reply ladder; the Arabic is a draft |
| `demo-script.md` | the three-minute demo, beat by beat |
| `demo.md` | the demo workspace, its ids, and the recorded rehearsal |
| `demo-reset.md` | the reset cycle: erase, re-register, prove the story, with timings |
| `demo-environment.md` | **blocked**: the public demo's eight open decisions, nothing built |
| `channels.md` | the four channel types, their cadence and posting rules; the groups and URLs are his to fill |
| `acquisition-plan.md` | the eight-week calendar from Day 1, the gate, and the pre-week-1 self-check |
| `outreach-log.md` | the local contact log's template; real rows live in gitignored `*.local.md` |

## The launch gate

Nothing in `channels.md`, `outreach-kit.md` or `acquisition-plan.md` is posted or sent until every line below is
true. "Posted after DoD" (`plan/10 §P7`) means this table, not a date. **Three items are red today** — G3, the
legal placeholders and the host — so the kit is prepared, not launched.

| # | must be true | proof lives in | today |
|---|---|---|---|
| 1 | **G3 green** — all 10 acceptance checks + costs < $70/mo | `plan/10` G3; `phases/P7/NOTES.md` §Opening | **RED** — G3 is not green, no staging |
| 2 | **every claim in a post is `evidence`** — no `draft-ar`, `pending` or `retired` id in the kit | `outreach-kit-copy.spec.ts` (5/5) | **GREEN** for the kit; `l-erasure` stays `draft-ar` and is not in a post |
| 3 | **the legal placeholders are gone** — `[ADDRESS]`, `[EMAIL]`, `[JURISDICTION]` replaced | `src/Web/Nabd.Web/public/legal/terms.html`, `privacy.html` | **RED** — all three remain; only the entity name is real |
| 4 | **the landing and `/signup?lang=ar` are reachable on a host** | `channels.md` §Today's honest state; ruling 2026-12-05 | **RED** — no host, no DNS, no TLS |
| 5 | **the demo resets in ≤ 10 minutes** | `demo-reset.md` (348 s = 5:48, recorded 2026-12-09) | **GREEN** as recorded; re-run it before launch |
| 6 | **the live contact log is outside git** | `.gitignore` rules 13–14; `outreach-log.md` §Acceptance | **GREEN** — `check-ignore` proof pasted there |
| 7 | **his word** — the first post is his hand | `channels.md` rule 8 | **HIS** — the agent posts, sends and contacts no one |

Two rules that do not bend: a red item is never called green, and it is never replaced by a promise. When items
1, 3 and 4 go green, the gate is re-read in full — a late item cannot ride on an earlier green.

**PDF:** open the Markdown in a browser or Markdown viewer and print to PDF — A4, 18 mm margins, 11 pt (or
90% scale), no headers or footers, background graphics off. The repository has no PDF tooling, and a designed
PDF is out of scope.
