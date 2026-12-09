# The outreach log — tracked template, local rows

**Written 2026-12-10 (P7 spec 06 S4) · the schema is in git; the contacts are not (D7). A commit that adds a
real name, number or response is a defect and is reverted, not amended.**

The gate's intent and paying numbers (`plan/01 §7.4`) are not in the database: they are counted from two local
files the owner keeps, so a weekly review reads rows instead of memory. Signups and activations are not here —
they come from `scripts/launch-funnel.sql` (S6).

## The two-file rule

| file | tracked? | holds |
|---|---|---|
| `docs/launch/outreach-log.md` | yes — this template | the columns, the vocabulary, one obvious example row |
| `docs/launch/outreach-log.local.md` | **no** — `.gitignore` | the live log; one row per contact |
| `docs/launch/outreach-icp.local.md` | **no** — `.gitignore` | the ICP list; who to approach and how |

To start: copy this file's log section to `outreach-log.local.md`, replace the `example` row, keep the header.

## The log

**One row per contact, not per message.** Update it in place as the contact moves; `date` is the last touch,
and the next touch is written in `next step` (with its date).

| date | contact | channel | stage | response | intent | next step | source |
|---|---|---|---|---|---|---|---|
| 2026-01-01 | Example Owner (fictional) | direct | messaged | none | none | nudge on 2026-01-04 | example row — replace |

**Vocabulary** (use these words, so counting is a filter and not a judgement):

- `channel`: `direct` · `group` · `referral` · `landing`
- `stage`, in ladder order: `messaged` · `nudged` · `replied` · `one-pager` · `demo` · `guide` · `trial` ·
  `pricing` · `paying` · `stopped`
- `response`: `none` · `replied` · `no` · `removed` (a group post taken down)
- `intent`: `none` · `pricing` (asked for pricing) · `bought` (paid, or a signed pilot)
- `source`: the channel in `channels.md`, a referral's name, or the post that produced the contact — local

## Counting the two log signals

- **expressed purchase intent** — rows with `intent = pricing` or `bought`, over rows with a `channel`;
- **paying** — rows with `intent = bought` (the gate asks for ≥ 2).

Reply rate, the assumption S3 waits to replace: `response = replied` ÷ rows reaching `messaged` or beyond.
Count it at the end of week 2, then weekly.

## The ICP list

Same rule: this is the template; the rows are `outreach-icp.local.md`, one per business.

| name | business | city | role | how reached | source | notes |
|---|---|---|---|---|---|---|
| Example Owner (fictional) | Example Coldstore | Example City | owner | walk-in | example row — replace | asked about night checks |

## Why local

This repository is public. A tracked log would publish real names, numbers, replies and buying intent,
permanently and in plain text — the same exposure as a tracked demo mailbox (spec 05 F10). Templates in git,
values on the machine: the log is read by the owner, not synced, not encrypted, and not a CRM (S4 Excludes).

## Acceptance (run 2026-12-10)

```
$ git check-ignore -v docs/launch/outreach-log.local.md
.gitignore:13:/docs/launch/outreach-log.local.md	docs/launch/outreach-log.local.md
$ git check-ignore -v docs/launch/outreach-icp.local.md
.gitignore:14:/docs/launch/outreach-icp.local.md	docs/launch/outreach-icp.local.md
$ git status --porcelain
(no output — the local rows are ignored, not untracked)
```

Both local files were created with one fake row for this proof, then removed; the rule stays.

## What this file is not

No CRM, no sync, no encryption, no web form, no automated follow-up. A row is typed by the owner.
