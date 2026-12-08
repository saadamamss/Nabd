# Nabd landing page

The public front door: one static page, Arabic by default with an English toggle, no build step,
no external request, no tracker. It lives in `src/LandingWeb`, next to `src/Web`, not inside the Angular app —
the product bundle does not have to load for a stranger to read this page (see spec 02 D1).

| file | what it is |
|---|---|
| `index.html` | both language blocks (`data-lang="ar"` and `data-lang="en"`) in one document |
| `styles.css` | all styles; logical properties, so RTL and LTR share them |
| `main.js` | the language choice (kept in `localStorage`), the document `lang`/`dir`, title and description, and `PRODUCT_URL` |
| `README.md` | this note |
| `fonts/` | IBM Plex Sans Arabic and IBM Plex Sans (woff2, OFL), loaded locally |
| `shots/en/` | the seven tour screenshots, all one shape (1.957), served from disk |

## Open it

From this folder:

```sh
cd src/LandingWeb
python3 -m http.server 8080
```

Then open <http://localhost:8080/>. Do not serve the repository root: it holds `.env` files and records that
are not meant to be reachable over HTTP. The page also opens from `file://`, but the language choice does not
persist there.

## One constant

`main.js` has the only coupling to the product:

```js
var PRODUCT_URL = 'http://localhost:4200';
```

Every `data-product-link` (`/signup?lang=ar`, `/signup?lang=en`, `/login`) is prefixed with it at load. Change
the constant when the app gets a real origin. The CTA carries the current language into signup because a page
on another origin cannot share the app's storage.

## The page

1. **Masthead** — brand, section anchors, language toggle, sign-in.
2. **Hero** — the tagline and `c-threshold`, one primary CTA, and a product panel drawn in HTML/CSS/SVG (no
   screenshot, no image request).
3. **Features** — `c-offline`, `c-history`, `c-isolation`, one card each.
4. **How it works** — the four steps, numbered by CSS counter.
5. **Any asset** — `c-generic` beside a template card (channels and units).
6. **Arabic and English** — `c-arabic` in a dark band.
7. **Pricing** — `c-price`, no figure published.
8. **Footer** — terms, privacy, sign-in, copyright. The first two point into the app (see Status).

Every visible sentence is either page chrome (headings, labels, the mock's sample values) or one of the seven
approved ledger rows above. The mock's numbers are illustrative UI, never a measured claim.

## Every sentence has a ledger row

Public claim copy comes from [`docs/launch/claims.md`](../../docs/launch/claims.md); each claim element carries
`data-claim="<id>"`. `src/Web/Nabd.Web/src/app/landing-copy.spec.ts` fails if an id has no row, if the two
languages drift out of mirror, if one block gains a section the other lacks, or if a forbidden phrase appears.
Do not add a public claim sentence without a row.

## Deliberately absent (2026-12-06)

- **A contact address.** The pricing sentence is exact, but its "tell us" link waits for `[EMAIL]`, which the
  owner does not have yet (spec 04's entity data).
- **The simulator, the CLI, and hardware setup steps.** The owner's ruling keeps the simulator internal; the
  device step says the pilot connects it with you.
- **Fonts from another source.** `fonts/` holds IBM Plex Sans Arabic and IBM Plex Sans (woff2, via
  `@fontsource`, OFL licence), loaded locally with `font-display: swap`. To use the product's own files instead,
  swap them in `fonts/` and keep the `@font-face` names.
- **Analytics or a cookie banner.** Nothing here sets a cookie or calls the network; the only storage is the
  language key in `localStorage`.

## Status

Not published, and must not be: the app has no host yet (the 2026-12-05 ruling). It does not wait on copy —
every `c-*` row behind it stands at `evidence` in the ledger (the Arabic was approved 2026-12-08) — only on an
origin. Nothing here sends a request, so it is safe to open locally.

The footer links `terms` and `privacy` through `PRODUCT_URL`, because spec 04 ships those pages with the app,
not with this folder. They resolve once `PRODUCT_URL` points at a real origin.

## Motion

All of it is decoration layered on a complete static page. With reduced motion, without JS, or on a touch
screen nothing is hidden and nothing moves.

- **Heartbeat line** (`.fx-pulse`): a static ECG trace along the hero's lower edge with one bright pulse
  travelling it. It is the signature element; keep new motion quieter than this.
- **Live mock**: the hero chart streams a short illustrative series that always stays inside the limit
  (`main.js`, `drawChart`). The numbers are sample UI, never a measured claim. The alert drops in after the
  line has run for a few seconds and the second room's dot turns amber.
- **Depth**: orbs, grid and the pulse line shift with scroll and pointer through `data-depth`-style CSS
  variables (`--d`, `--sy`, `--mx`, `--vy`) using the `translate` property, so they never fight transforms.
  Text never moves. Off below 768px and under reduced motion.
- **Reveals** are CSS animations triggered by `.in-view`; headings are split into whole words at runtime
  (never letters, so Arabic joins stay intact). Steps fill their line in order; the last circle is amber
  because the last step is the alert.
- Decorative nodes (`.fx`, `.blob`, `.lang-glyphs`, the chart dot) carry no text and are mirrored in both
  language blocks, so the copy spec is unaffected.

## Tour screenshots

`shots/en/*.webp` are the app's own captures, taken from `src/Web/Nabd.Web/public/guide/*.png` — the same seven
steps the in-app guide uses. Five were taken at 1.957; the rules and history pages came out taller (1.51 and
1.15), so those two are cropped from the top to the same 1.957 — the heading that names the step sits at the top,
and the table stays one size from the first step to the last. Every `<img>` declares its file's real
`width`/`height`, so a lazy image cannot shift the panel while it loads, and `object-fit: cover` never has a
pixel to trim.

The device token in `04-token` is painted over, not blurred: a blur on a 30-character secret is not a redaction.
Regenerating from `public/guide/` must repeat that step — the guide copy still shows a live token.

The frame's shape is one line in `styles.css` (`aspect-ratio: 1838 / 939`). A replacement capture at a different
ratio has to be cropped to it first, or the frame will trim its edges.

Both language blocks use the English captures today; when Arabic captures exist, add `shots/ar/` and point the
Arabic block's `src` there. The current set shows test fixtures (`gate-flip`, `load-a-*`, "Gate b", and a
factory of CNC mills) — it is honest about the product but not yet the cold-chain story the page tells.

## Performance rules

Scroll handlers never set a CSS variable on `html` or on a section: that restyles the whole subtree every frame.
Depth layers get `style.translate` directly, reads happen before writes, and the only elements that move on
their own are the heartbeat line and the live chart. Keep it that way when adding sections.

