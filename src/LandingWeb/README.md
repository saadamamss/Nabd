# Nabd landing page

The public front door: one static page, Arabic by default with an English toggle, four files, no build step,
no external request, no tracker. It lives in `src/LandingWeb`, next to `src/Web`, not inside the Angular app —
the product bundle does not have to load for a stranger to read this page (see spec 02 D1).

| file | what it is |
|---|---|
| `index.html` | both language blocks (`data-lang="ar"` and `data-lang="en"`) in one document |
| `styles.css` | all styles; logical properties, so RTL and LTR share them |
| `main.js` | the language choice (kept in `localStorage`), the document `lang`/`dir`, title and description, and `PRODUCT_URL` |
| `README.md` | this note |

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
8. **Footer** — sign-in and copyright only.

Every visible sentence is either page chrome (headings, labels, the mock's sample values) or one of the seven
approved ledger rows above. The mock's numbers are illustrative UI, never a measured claim.

## Every sentence has a ledger row

Public claim copy comes from [`docs/launch/claims.md`](../../docs/launch/claims.md); each claim element carries
`data-claim="<id>"`. `src/Web/Nabd.Web/src/app/landing-copy.spec.ts` fails if an id has no row, if the two
languages drift out of mirror, if one block gains a section the other lacks, or if a forbidden phrase appears.
Do not add a public claim sentence without a row.

## Deliberately absent (2026-12-06)

- **Terms and privacy links.** They arrive with spec 04; the footer has no legal links until those pages exist.
- **A contact address.** The pricing sentence is exact, but its "tell us" link waits for spec 04's `[EMAIL]`.
- **The simulator, the CLI, and hardware setup steps.** The owner's ruling keeps the simulator internal; the
  device step says the pilot connects it with you.
- **Fonts shipped as files.** The stack names IBM Plex first and falls back to system Arabic/Latin faces. To use
  the product's exact files, copy the `.woff2` from `src/Web/Nabd.Web/public/fonts/` into `src/LandingWeb/fonts/`
  and add `@font-face` rules — still no external request.
- **Analytics or a cookie banner.** Nothing here sets a cookie or calls the network; the only storage is the
  language key in `localStorage`.

## Status

Not published, and must not be: the app has no host yet (the 2026-12-05 ruling). The seven Arabic cells in
the ledger are the owner's text and stand at `evidence`. Nothing here sends a request, so it is safe to open
locally.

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
