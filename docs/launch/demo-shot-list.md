# The demo recording — shot list

**Written 2026-12-10 (close-out C2) · for the owner's hand: the agent prepares, he records.**

The narration is [docs/launch/demo-script.md](demo-script.md): 362 words, **2:25–2:47** spoken, over the
simulator's five-minute `warmup-demo` profile. This page is only the camera side — what to open, what to
capture, and what must never be in frame.

## Pre-flight (10 minutes before recording)

- [ ] Rig up: Postgres + EMQX (`--profile mqtt`), API, ProcessingHost, web.
- [ ] The e-mail channel is configured — a fresh rig sends `failed: email channel is not configured`. The
      one command is in [demo.md](demo.md) §"The email caveat".
- [ ] Run the reset ([demo-reset.md](demo-reset.md), **5:48** total) so the workspace shows **one** `Cold room`.
      More than one card means a leftover rehearsal: reset again, do not narrate around it.
- [ ] Rehearse once with `./scripts/demo-rehearsal.sh --email '<demo mailbox>' --password <typed>`; last green
      run opened the alert at **`t0+156.999`** and the e-mail row read `sent` **2.02 s** after the fire.
- [ ] Three tabs: `/overview` (the card), `/alerts` (live over the socket), the demo mailbox.
- [ ] Notifications off, bookmarks bar off, browser zoom 100 %, window **1920×1080**.

## Recording

- Screen recorder at **1920×1080, 30 fps**, whole browser window (not the desktop), microphone on.
- Two takes: one dry (no talking) to check the timings, one for the words. Keep the dry take — it is the
  fallback if the live alert is missed.
- Start the clock at the **first green card**, not at the shell command: `t0` is the first reading's own
  timestamp, and build/MQTT connect would otherwise sit inside the measured window.
- Do not speed up the silent first minute. The silence is the product.

## The shots

| t (s) | screen | capture | note |
|---|---|---|---|
| 0 | `/overview` | hold, whole window; the green **Healthy** card, asset name visible | no cursor movement for the first 5 s |
| 0–60 | `/overview` | slow hold; cut nothing | the honest "nothing happens" minute |
| 60 | `/overview` → `/alerts` | click the tab; the 9.5 °C spike is on the card's reading | show the alerts list staying empty |
| 66–96 | `/alerts` | hold; the list is still empty | the compressor climb is invisible by design |
| 96–97 | `/alerts` | hold | crossing 8 °C is not the event; say it |
| **157** | `/alerts` | the new row appears **live** — no refresh | the key shot; keep the pointer off the row until it lands |
| ~161 | mailbox | cut to the inbox; open "Temperature above limit" | **blur the recipient address** before publishing |
| 157–300 | `/overview` | card now **Warning** + open-alert button | one alert for the episode |
| close | `/assets/:id/history`, 1h | the whole episode in one line | scroll slowly; the chart loads on open |

## Never in frame

- The **device token** — shown once at mint. Do not record `/devices/:id` token screens or the terminal that
  minted it.
- A real e-mail address, a real name, `.env`, JWTs, DevTools, or any `*_PEPPER`/`*_SECRET` value.
- More than one `Cold room` card; that is a leftover, not a demo.

## After the take

- Trim the head/tail, keep the full minute of silence, blur the mailbox address.
- Check the alert timestamp on screen matches the spoken "two and a half minutes".
- Store the file **locally** (`docs/launch/demo-YYYY-MM-DD.mp4` is fine) — do **not** commit a video.
- Publishing waits on a host: the launch gate is red (no host, no legal entity data, G3). Until then the
  recording is for the owner's own review, not a public page.

## What only the owner can confirm

The pace (he accepted it on 2026-12-09: *"the read time is good"*), the voice, and whether the recording is
honest about the simulator. The agent cannot read aloud or operate the browser.
