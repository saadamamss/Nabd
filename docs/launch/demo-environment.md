BLOCKED — no host exists (owner ruling 2026-12-05). Nothing here is built.

# The public demo — eight questions, and nothing else

This is the parked specification of a **public** demo: a stranger opens a URL and watches the same four
beats that `docs/launch/demo-script.md` narrates. It is written because the questions are cheap to answer on
paper and expensive to answer after a host exists. The ruling of 2026-12-05 stands: no host, no TLS, no DNS,
no container, no scheduled job, no UI change was made for this page, and none will be until the owner says
otherwise.

Read it as a questionnaire. Each section is one decision, opening with the fact measured on the rig today and
closing with the question. Answers 1–3 decide whether the rest matters at all.

## What exists today — all of it on localhost

| what | where | state |
|---|---|---|
| the demo workspace | tenant `056dad35-9af1-4f5d-9cd9-9cfb358b0850` (`nabd-demo`), `docs/launch/demo.md` | real, created through `POST /api/v1/tenants`; 1 asset, 1 open alert |
| the story | `docs/launch/demo-script.md` | 362 spoken words, four beats, no live chart |
| the proof it happens | `scripts/demo-rehearsal.sh` | exit 0 on the post-reset run: 0 alerts before t0+120, alert on the first eligible reading, email row 2.02 s `sent` |
| the reset | `docs/launch/demo-reset.md` | erase 1 s, re-register 1 s, rehearsal 314 s, total 5:48 |
| the hosts | `Nabd.ApiHost` on `127.0.0.1:5109`, `Nabd.ProcessingHost`, Postgres/EMQX/RabbitMQ in Docker | a dev rig, not a deployment |

**Not built:** a public host, TLS, a domain, an anonymous read path, a DEMO badge, a scheduler, a published
credential, and a simulator that runs without a person starting it. Every one of those is a consequence of the
answers below, not a task this document can start.

## 1. Where does it run, and who terminates TLS?

Fact: the API listens on plain HTTP on `127.0.0.1:5109` and there is no reverse proxy, no certificate and no
domain in the repository. Every URL in the launch docs is localhost.

**Question 1 — which host and domain, and is TLS terminated by the host's proxy or by us?**

## 2. What publishes the readings while nobody is watching?

Fact: the story is not a static seed. `scripts/demo-rehearsal.sh` mints a fresh asset, a fresh device and a
rule, then runs a simulator for **310 s**, and the alert exists only because a crossing happened during that
run. Nothing publishes in the background today. A public workspace left alone sits at its last reading forever,
and the visitor who arrives after the run sees a freezer at 4 °C and no story.

**Question 2 — does a simulator loop on the host (a process that must be supervised and is not in this
repository), or does the public demo accept that the story only happens during a manned demo?**

## 3. Anonymous read, or one published login?

Fact: there is no anonymous read path. `AllowAnonymous` is on the credential doors (login, refresh, logout,
reset-request, reset-confirm), the signup door and the ingest door only; every other read is tenant-scoped by
the caller's token. So "a stranger opens the URL" means one of exactly two things: a **published credential**
(a real admin login, shared), or a **new anonymous read-only path** (product code, not this spec).

A published admin credential is not a viewer credential. Whoever holds it can rename or archive the asset,
mint and revoke devices, change the demo password, and **add a user** to the workspace. The last two are the
expensive ones: the password change breaks the published login, and every user in the tenant receives the
alert mail, so an added user starts mailing whatever address the visitor typed. (There is no email-edit door —
the admin row's own address cannot be changed from inside the product.)

**Question 3 — publish the demo admin's login, or build a read-only anonymous view?** If the first, what is
published with it, and who watches for a changed password between resets?

## 4. How often is it re-armed, and is the erase acceptable?

Fact: one reset costs **348 s** (5:48) end to end and produces a **new tenant uuid** — the ids in
`docs/launch/demo.md` change every time, and any bookmark to a deep link dies with them. The seeded rule also
carries a **60-minute cooldown**: once a visitor resolves the alert, the next crossing inside the hour is
suppressed, so the fresh story is genuinely fresh only until the first visitor resolves it. The signup door is
limited to **10 attempts an hour per IP**; a reset is one attempt, but the limiter is in memory and a
restart clears it.

**Question 4 — nightly reset, reset-on-demand before a manned demo, or no reset at all?** And during the
erase: is a login that lands in the two-second window simply refused?

## 5. What guards the email channel?

Fact: `notifications.channel_config` holds **one global email row** (`enabled = true`), sealed with
`Nabd.Secrets`; there is no per-tenant switch, and the app has no write grant on the table. The recipients are
**every user in the tenant** (`UserDirectory.RecipientsAsync` reads `identity.users` by tenant), so the thing
separating "the demo mails its owner" from "the demo mails anyone" is the set of users. A visitor holding the
published credential cannot edit the admin row's address, but can add a user with any address, and every
subsequent alert crossing mails it too.

**Question 5 — accept that the demo mails every user a visitor can add, or disable the email channel on the
rig (which also disables it for every other tenant)?** A per-tenant email switch would be product code and is
not proposed here.

## 6. Does the page say it is a demo?

Fact: there is no DEMO badge. The dashboard renders the workspace exactly as it renders a customer's, and
spec 03 S4 (the in-product demo) deliberately did not build one either. A public URL with no badge shows
"Cold room, Demo" and a real-looking alert.

**Question 6 — build the badge (a UI change, your word, not this spec), or accept that the URL alone is the
disclosure?**

## 7. Is the published login throttled enough?

Fact: login failures are throttled by `LoginThrottle`, keyed `ip:<address>|account:<email>`: the fifth
failure starts a doubling band (1 s, 2 s, 4 s … capped at 4096 s), the record slides away after 15
minutes without a failure, and success clears it. It is in memory, so a restart clears every band. Because the key includes the IP, one hostile
address **cannot lock the shared account** — it delays only itself.

**Question 7 — is the default (5 failures, doubling, 15-minute slide, no lockout) the right posture for a
credential that is printed in public?** If the demo login is published, raising the per-IP band does not
protect the account; only rotation does.

## 8. Who holds the kill switch, and what does a visitor see when it is thrown?

Fact: `identity.tenants.is_active` is the switch, flipped from the platform console. It is enforced at session
open — login **and** refresh both pass through the same gate — so a disabled tenant cannot mint a new access
token; a token already issued lives out its **15 minutes**. The caller receives a refusal, not an explanation.

**Question 8 — who is allowed to flip it, and is a 15-minute tail acceptable when the demo is being abused?**
The alternative — revoking the demo user's sessions per incident — is a console operation, not an automatic one.

## The acceptance this document cannot meet

A public demo is done when all of the following are true, and today none of them is:

1. A stranger on a phone, in a fresh profile with no cookies, opens the URL and sees the four beats within
   three minutes — with the published credential or without an account.
2. That session can read and write **only** the demo tenant; another tenant's data is unreachable from it.
3. The alert in that session is the same alert the rehearsal proves: opened on the first eligible reading,
   email row `sent`, 0 alerts before t0+120.
4. One command re-arms it, and the workspace afterwards holds exactly 1 asset and 1 open alert (measured:
   348 s for the full cycle).
5. The kill switch takes the demo off the air within 15 minutes of being flipped.

The evidence would be new-profile screenshots per beat plus a pasted reset cycle. There is none, because
there is no host.

## Risks, if it is ever built

- **A published credential is a public admin.** The reset repairs a changed password or email, at the cost of
  erasing whatever the last visitor did — including a visitor who was mid-story.
- **The story decays.** One run arms one hour of cooldown; after a resolution the demo is quiet until the next
  crossing or the next reset.
- **Mail goes to every user in the tenant.** A visitor can add one with any address and every alert then
  mails it too; an anonymous `reset-request` for the admin address mails that row as well (its fifth attempt
  starts the same doubling band as login).
- **Abuse writes.** A minted device token can publish readings; HTTP ingestion is capped at 30 readings a
  minute per device, the MQTT path has no such cap.
- **It looks like a customer.** Without a badge, the only signal is the URL.
- **Deep links die at every reset**, because the tenant uuid changes.

Nothing in this file is built. The ruling stands until you change it.
