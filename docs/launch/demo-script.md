# The demo — three minutes, beat by beat

**Written 2026-12-09 (P7 spec 05 S1) · draft for the owner · rehearse with `scripts/demo-rehearsal.sh` first.**

This is the script you read aloud while the product runs. The timeline is fixed by the simulator's
`warmup-demo` profile: five minutes of wall clock, three of them narrated. Do not speed it up by hand.

**Two screens, one inbox.** Before you start, open three tabs:

1. `/overview` — the dashboard card for the demo asset (`Cold room`).
2. `/alerts` — the alerts list. This page is live over the socket; new alerts appear without a refresh.
3. the demo mailbox — where the email lands.

Say the numbers exactly as written; each one is sourced at the bottom of this file.

---

## The beats

| t (s) | on screen | what you click | what you say |
|---|---|---|---|
| 0 | `/overview`, the `Cold room` card, green **Healthy** | nothing | "This is a cold room. Four degrees, and the card is green, which means every reading is inside the limits we set for it. Two limits, actually: a floor of two degrees and a ceiling of eight." |
| 0–60 | the card stays green | nothing | "The sensor sends one reading a second. Every reading is checked against those limits, and every reading is stored, so a problem at two in the morning can be reconstructed in the morning instead of guessed at. For the first minute, nothing happens — and that is the honest picture of a room that is working." |
| 60 | a six-second spike: the reading jumps to 9.5 °C, **above** the 8 °C limit | switch to `/alerts` | "Now someone opens the door. Nine and a half degrees — above our limit. Watch the alerts page. Nothing. No alert, no email, no badge. The rule is not 'above eight'. It is 'above eight for sixty continuous seconds'. A door that stands open for a few seconds is not an incident, and a product that treats it as one gets switched off in the first week." |
| 66 | nothing changes | stay on `/alerts` | "The door closes — but the reading doesn't come back down. The compressor has failed, and it is going to keep climbing. This is what the first minute was for: not a spike, a trend." |
| 96–97 | the reading passes 8 °C | stay on `/alerts` | "It has just passed eight again, and still nothing fires. You can't see this part on this screen, and that is the point: crossing a line is not the event. Staying across it is." |
| 157 | the alert appears in the list, live; on `/overview` the card now reads **Warning** with an **open alert** button | point at the new row; switch to `/overview` to show the card | "Two and a half minutes in, it is still above eight, so now we alert. One alert for the episode, not one per reading. If it crosses again within the hour, the rule stays quiet and logs it instead of paging you twice for the same fridge." |
| ~161 | the inbox: "Temperature above limit" | open the email | "And it is already in your inbox — twelve degrees, which sensor, and when it started. If nobody is sitting in front of this dashboard, the mail is the alarm." |
| 157–300 | the reading holds at 12 °C | nothing | "It stays at twelve until someone fixes the fridge or acknowledges the alert. The alert, the email and the readings are one record of the same episode." |

**Close (after the reading holds):** open `/assets/:assetId/history` on the 1h range.

"Afterwards, the history shows the whole episode: the door spike, the flat minute, the climb, the hold.
The alert and the reading are on the same record."

Then acknowledge the alert from `/alerts/:alertId`, or leave it for the reset — this profile ends at 12 °C,
so it does not resolve by itself — and stop the simulator.

---

## The two questions you will be asked

**"Why didn't it alert at the door?"**
Because six seconds is not a fault. The rule is *60 continuous seconds outside the limit*, so a door that
opens for a few seconds costs nobody a night's sleep. That silence is the product, not a gap.

**"Why 60 seconds, and can I change it?"**
Noise control: without a window, every defrost cycle pages someone. The window is per channel — open
`/devices/:deviceId/rules` and it is the `duration` field on the temperature rule (60 s here). The
threshold is on the same row: 2 to 8 °C.

---

## Before you say a word

- The demo workspace exists and the rehearsal has passed on today's build (`docs/launch/demo.md` has the
  ids; `scripts/demo-rehearsal.sh` re-runs it).
- The workspace shows **one** `Cold room` card. Each rehearsal adds one (the 60-minute cooldown makes a fresh
  asset necessary), so if the dashboard shows more than one, run the reset before narrating.
- The email channel is configured. On a fresh rig `notifications.channel_config` is empty and every email is
  `failed: email channel is not configured`; the one command that fixes it is in `docs/launch/demo.md`.
- The reading is fed by the simulator, not hardware. Say so if asked — it is a simulated device sending
  readings through the same door a real one uses.
- Do not add a second user to the workspace, and do not enter a viewer's email anywhere: the mailbox is
  the only guard on where real mail goes.

---

## Arabic — draft, awaiting the owner's edit

Labelled blocks, each paired with its English source (the beats above are longer; these are the core
sentences of each beat). Nothing here is published; it is a starting point for the owner's own words.

**EN source:** This is a cold room. Four degrees, and the card is green, which means every reading is inside the limits we set for it.
**AR draft:** هذه غرفة تبريد. أربع درجات، والبطاقة خضراء، أي أن كل قراءة داخل الحدود التي حدّدناها لها.

**EN source:** Now someone opens the door. Nine and a half degrees — above our limit. Watch the alerts page. Nothing.
**AR draft:** الآن يفتح أحدهم الباب. تسع درجات ونصف — أعلى من الحد المسموح. انظر إلى صفحة التنبيهات. لا شيء.

**EN source:** The door closes — but the reading doesn't come back down. The compressor has failed, and it is going to keep climbing.
**AR draft:** يُغلق الباب، لكن القراءة لا تعود إلى الانخفاض. تعطّل الضاغط، وستستمر الحرارة في الارتفاع.

**EN source:** Two and a half minutes in, it is still above eight, so now we alert. One alert for the episode, not one per reading.
**AR draft:** بعد دقيقتين ونصف، ما زالت أعلى من ثمانٍ، والآن فقط ننبّه. تنبيه واحد للحادثة، لا تنبيه لكل قراءة.

**EN source:** And it is already in your inbox — twelve degrees, which sensor, and when it started.
**AR draft:** وهو في بريدك بالفعل — اثنتا عشرة درجة، وأي مستشعر، ومتى بدأ.

**EN source:** Afterwards, the history shows the whole episode: the door spike, the flat minute, the climb, the hold.
**AR draft:** بعد ذلك يُظهر السجل الحادثة كاملة: ارتفاع الباب، والدقيقة الثابتة، والصعود، والثبات.

---

## Where the numbers come from

- Profile (60 s stable, a 6 s door at 9.5 °C, a 60 s ramp 4 → 12 °C, then hold): `src/Tools/Nabd.Simulator/WarmupDemo.cs` — `StableSeconds`, `DoorSeconds`, `DoorValue`, `RampSeconds`, `HoldSeconds`, `LimitCelsius = 8.0`, `SignalWindowSeconds = 60`.
- Why 8 °C is crossed at t=96/97 and the alert's earliest moment is t=157: the ramp is linear 4 → 12 over 60 s from t=66, so 8.0 is reached at t=96 and the first sample strictly above it is t=97; the rule needs 60 s, so t=157.
- Seeded rule (2–8 °C, 60 s, warn severity, 60 min cooldown): `src/Modules/Assets/Nabd.Assets/DeviceLifecycle.cs`, the mint's rule seed.
- Measured on 2026-11-21: the alert was visible **+0.474 s** after the t=157 marker and the email row landed **+4.33 s** after the fire — `docs/perf/2026-11-22-p4-warmup-demo.md`.
- The card's pill reads **Warning**, not "alert", for this rule: `db/migrations/0028__*.sql` maps a non-critical open alert to `warning`; `alert` is reserved for critical. The alert row's own status is `open`.
- There is no live chart in this build: `/overview` shows the pill, the last-seen time and the open-alert button; `/assets/:id/history` draws the line but only when it is loaded. The script shows the history at the close for that reason.

## Duration

Spoken text is **362 words** (`wc -w` over the beat column, 333; the final line, 29). At 150 words per
minute that is **2:25**; at 130 wpm, **2:47** — enough to cover the ramp without filling the silent hold. The
agent cannot read aloud, so this is a word-count estimate, not a timed read. **The owner read it and accepted
the pace on 2026-12-09** (*"the read time is good"*); if a stopwatch ever disagrees, the stopwatch wins and
this paragraph carries its number.
