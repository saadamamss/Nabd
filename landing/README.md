# Nabd landing page

The public front door: one static page, Arabic by default with an English toggle, four files, no build step,
no external request, no tracker.

| file | what it is |
|---|---|
| `index.html` | both language blocks (`data-lang="ar"` and `data-lang="en"`) in one document |
| `landing.css` | all styles; logical properties, so RTL and LTR share them |
| `landing.js` | the language choice (kept in `localStorage`), the document `lang`/`dir`, and `PRODUCT_URL` |
| `README.md` | this note |

## Open it

From the repository root:

```sh
python3 -m http.server 8080
```

Then open <http://localhost:8080/landing/>. The page also opens from `file://`, but the language choice does
not persist there.

## One constant

`landing.js` has the only coupling to the product:

```js
var PRODUCT_URL = 'http://localhost:4200';
```

Every `data-product-link` (`/signup?lang=ar`, `/signup?lang=en`, `/login`) is prefixed with it at load. Change
the constant when the app gets a real origin. The CTA carries the current language into signup because a page
on another origin cannot share the app's storage.

## Every sentence has a ledger row

Public copy comes from [`docs/launch/claims.md`](../docs/launch/claims.md); each claim element carries
`data-claim="<id>"`. `src/Web/Nabd.Web/src/app/landing-copy.spec.ts` fails if an id has no row, if the two
languages drift out of mirror, or if a forbidden phrase appears. Do not add a public sentence without a row.

## Deliberately absent (2026-12-06)

- **Terms and privacy links.** They arrive with spec 04; the footer has no legal links until those pages exist.
- **A contact address.** The pricing sentence is exact, but its "tell us" link waits for spec 04's `[EMAIL]`.
- **The simulator, the CLI, and hardware setup steps.** The owner's ruling keeps the simulator internal; the
  device step says the pilot connects it with you.
- **Fonts shipped as files.** The stack names IBM Plex first and falls back to system Arabic/Latin faces. To use
  the product's exact files, copy the `.woff2` from `src/Web/Nabd.Web/public/fonts/` into `landing/fonts/` and
  add `@font-face` rules — still no external request.

## Status

Not published, and must not be: the Arabic is the owner's draft (`draft-ar` rows in the ledger), and the app has
no host yet (the 2026-12-05 ruling). Nothing here sends a request, so it is safe to open locally.
