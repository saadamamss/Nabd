# The outreach kit — the first message, the nudge, and the ladder

**Written 2026-12-10 (P7 spec 06 S2) · the Arabic is a draft, the English is its source · every product sentence
carries the `data-claim` id of its ledger row, and all three are `evidence` in `claims.md`. Nothing has been
sent; nothing is sent by the agent.**

This is the words half of the weekly work in `channels.md`. One message for a first contact, one nudge three
days later, then stop; and after a reply, one rung of the ladder per reply. The cadence is the plan's
(`acquisition-plan.md`, S3), the contacts live in the local log (S4), and the gate is `README.md` (S5).

## The first message

<!-- first-message:start -->

**EN source:** (send this in English only if the contact writes English; the Arabic below is the default)

Your cold room can warm up overnight and nobody finds out until the stock is at risk.

<!-- data-claim: c-threshold -->
Nabd checks each reading against the limits you set and alerts you when one crosses.

<!-- data-claim: c-offline -->
If a device stops reporting past its window, one alert is raised, and it resolves when the device returns.

<!-- data-claim: c-price -->
Pricing is on request — tell us the assets you run and we will send the Starter terms in writing.

Reply here, or start a workspace: /signup?lang=ar

**AR draft — awaiting the owner's edit:**

قد ترتفع حرارة غرفتك الباردة بين ليلة وضحاها دون أن ينتبه أحد حتى تصبح البضاعة في خطر.

<!-- data-claim: c-threshold -->
يراجع نبض كل قراءة وفق الحدود التي تحددها، وينبّهك فور تجاوز أي حد.

<!-- data-claim: c-offline -->
إذا توقّف جهاز عن إرسال القراءات وتجاوز المهلة المحددة، يصدر تنبيه واحد، ويُغلق تلقائيًا عند عودة الجهاز.

<!-- data-claim: c-price -->
التسعير حسب الطلب؛ أخبرنا بعدد الأصول التي تشغّلها وسنرسل لك شروط باقة Starter كتابيًا.

ردّ هنا، أو ابدأ مساحة عمل: /signup?lang=ar

<!-- first-message:end -->

Five lines, one link, no attachment, no attachment-like "see the deck". The link is the one CTA from
`channels.md`; it becomes an absolute address on whatever host the launch gate turns green, and until then this
is a draft with a path where the host will be.

The first line is the problem, not the product: it starts from the person's own night shift, and the claims
come after it. If you replace that line, keep the message at five lines and one link — the copy test counts
the message, not the scaffolding.

## The nudge (one, after three days)

**EN source:** Just checking this reached you — happy to set up a pilot on your own cold room.

**AR draft — awaiting the owner's edit:** أتابع فقط للتأكد من وصول رسالتي — يسعدني تجهيز تجربة على غرفتك الباردة.

Then stop. No third message, no second channel in the same week, and a "no" is logged, not argued with
(`channels.md`, direct-outreach fallback).

## After a reply — the ladder

One rung per reply, in this order:

1. **the one-pager** (`one-pager-ar.md` / `one-pager-en.md`) — sent only after they ask what it does;
2. **the demo story** (`demo-script.md`) — the 310-second warmup narrated, for the person who wants to see it;
3. **the guide** (`/how-it-works`, public on `main`) — when they want the walkthrough without a call;
4. **the trial** (`/signup?lang=ar`) — when they ask how to start; the free Design Partner POC is offered in
   writing at this point, not in the first message.

Never send the next rung unsolicited, and never send two rungs at once. The ladder exists so a busy operator
gets one decision per reply, not a folder.

## Rules

1. **Arabic first.** The Arabic block is the message; the English is the source you review. Both are drafts
   until you edit them, and the file says so.
2. **One link, and it is `/signup?lang=ar`.** No second link, no shortener, no tracking parameter, no
   attachment in the first contact.
3. **Claims are the ledger's.** Every product sentence carries a `data-claim` id whose row is `evidence` in
   `claims.md`; `draft-ar` is not publishable in Arabic, and `pending` / `retired` never appear. The retired
   simulator sentence is not in this file at all.
4. **No customer name, logo or number without written permission** — and no customer counts, ever.
5. **Log every contact** in the local log (S4): date, channel, stage, response, intent, next step. The gate's
   intent number is counted from that file, not from memory.
6. **Nothing is sent by the agent.** The first message is your hand, after the launch gate and your word.

## What this file is not

No email sequence, no newsletter, no CRM, no scheduler, no A/B test. One message, one nudge, one ladder — the
smallest kit that can produce the gate's first conversations.
