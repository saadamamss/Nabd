import { readFileSync } from 'node:fs';
import { join } from 'node:path';

/**
 * The landing page is buildless static HTML in `src/LandingWeb`. These facts read the real files, so a
 * sentence cannot reach the page without a `docs/launch/claims.md` row, and neither language can drift.
 */

const REPO = join(process.cwd(), '..', '..', '..');
const LANDING = join(REPO, 'src', 'LandingWeb');

const html = readFileSync(join(LANDING, 'index.html'), 'utf8');
const css = readFileSync(join(LANDING, 'styles.css'), 'utf8');
const js = readFileSync(join(LANDING, 'main.js'), 'utf8');
const ledger = readFileSync(join(REPO, 'docs', 'launch', 'claims.md'), 'utf8');

const LANGS = ['ar', 'en'] as const;
type Lang = (typeof LANGS)[number];

function blockOf(lang: Lang): string {
  const start = html.indexOf(`<!-- lang:${lang} -->`);
  const end = html.indexOf(`<!-- /lang:${lang} -->`);
  expect(start, `the ${lang} block is marked`).toBeGreaterThanOrEqual(0);
  expect(end, `the ${lang} block closes`).toBeGreaterThan(start);
  return html.slice(start, end);
}

function normalize(value: string): string {
  return value
    .replace(/<[^>]+>/g, '')
    .replace(/\s+/g, ' ')
    .trim();
}

function textOf(source: string): string {
  return normalize(source.replace(/<!--[\s\S]*?-->/g, ' '));
}

interface LedgerRow {
  en: string;
  ar: string;
  status: string;
}

const rows = new Map<string, LedgerRow>();
for (const line of ledger.split('\n')) {
  if (!line.startsWith('| `')) continue;
  const cells = line.split('|').map((cell) => normalize(cell));
  const id = cells[1].replaceAll('`', '');
  rows.set(id, {
    en: cells[2],
    ar: cells[3],
    status: cells[6].replaceAll('`', ''),
  });
}

function copyKeys(block: string): string[] {
  return [...block.matchAll(/data-copy="([^"]+)"/g)].map((match) => match[1]).sort();
}

function claimElements(block: string): { id: string; text: string }[] {
  return [...block.matchAll(/<p[^>]*data-claim="([^"]+)"[^>]*>([\s\S]*?)<\/p>/g)].map((match) => ({
    id: match[1],
    text: normalize(match[2]),
  }));
}

describe('landing page copy', () => {
  it('carries both language blocks with identical, unique copy keys', () => {
    const ar = copyKeys(blockOf('ar'));
    const en = copyKeys(blockOf('en'));

    expect(ar.length).toBeGreaterThan(20);
    expect(new Set(ar).size).toBe(ar.length);
    expect(en).toEqual(ar);
  });

  it('writes every claim word for word from the ledger, in both languages', () => {
    for (const lang of LANGS) {
      const elements = claimElements(blockOf(lang));
      expect(elements.length, `claims in ${lang}`).toBeGreaterThan(0);

      for (const { id, text } of elements) {
        const row = rows.get(id);
        expect(row, `${id} must have a ledger row`).toBeDefined();
        expect(text, `${id} in ${lang}`).toBe(lang === 'ar' ? row?.ar : row?.en);
      }
    }
  });

  it('never writes a pending or retired claim', () => {
    for (const lang of LANGS) {
      for (const { id } of claimElements(blockOf(lang))) {
        const status = rows.get(id)?.status;
        expect(status, `${id} must have a ledger row`).toBeDefined();
        expect(status, `${id} is pending until its evidence lands`).not.toBe('pending');
        expect(status, `${id} was retired`).not.toBe('retired');
      }
    }
  });

  it('uses no forbidden phrase in either language', () => {
    const text = textOf(html);
    const forbidden: RegExp[] = [
      /\bmission-critical\b/i,
      /\bguaranteed\b/i,
      /\bunlimited\b/i,
      /\bAI\b/,
      /\breal-time\b/i,
      /\bzero downtime\b/i,
      /\btrusted by\b/i,
      /\bISO\b/,
      /\bSOC ?2\b/i,
      /\buptime\b/i,
      /\b\d+(\.\d+)?\s?%/,
      // The simulator stays internal (owner's ruling, 2026-12-06); no CLI either.
      /\bsimulator\b/i,
      /\b(dotnet|CLI|broker|payload|firmware|SSID)\b/i,
      /nabd-setup/i,
      /مضمون/,
      /غير محدود/,
      /الذكاء الاصطناعي/,
      /في الوقت الفعلي/,
      /بدون توقف/,
      /موثوق من/,
      /نسبة توف/,
      /محاكي/,
    ];

    for (const pattern of forbidden) {
      expect(text, `forbidden: ${pattern}`).not.toMatch(pattern);
    }
  });

  it('has exactly one h1 in each language block', () => {
    for (const lang of LANGS) {
      const headings = blockOf(lang).match(/<h1\b/g) ?? [];
      expect(headings.length, `h1 in ${lang}`).toBe(1);
    }
  });

  it('keeps the two language blocks in the same structure', () => {
    const patterns = [
      /<section\b/g,
      /<article\b/g,
      /<h2\b/g,
      /<h3\b/g,
      /data-claim="/g,
      /data-product-link/g,
      /class="mock"/g,
    ];

    for (const pattern of patterns) {
      const count = (lang: Lang) => blockOf(lang).match(pattern)?.length ?? 0;
      expect(count('en'), `structure drifted: ${String(pattern)}`).toBe(count('ar'));
    }
  });

  it('makes no external request', () => {
    const targets = [...html.matchAll(/(?:href|src)="([^"]*)"/g)].map((match) => match[1]);
    expect(targets.length).toBeGreaterThan(0);

    for (const target of targets) {
      expect(target).not.toMatch(/^(?:[a-z]+:)?\/\//i);
    }

    expect(css).not.toMatch(/@import\s+url\(/i);
    expect(html).not.toMatch(/@import\s+url\(/i);
    expect(css + js).not.toMatch(/\bfetch\s*\(/);
    expect(js).not.toMatch(/XMLHttpRequest|sendBeacon/);
  });

  it('points each call to action at signup with its own language', () => {
    for (const lang of LANGS) {
      const ctas = [...blockOf(lang).matchAll(/<a\b[^>]*data-cta[^>]*>/g)].map(
        (match) => match[0].match(/href="([^"]+)"/)?.[1] ?? '',
      );

      expect(ctas.length, `CTA count in ${lang}`).toBe(1);
      expect(ctas[0].endsWith(`/signup?lang=${lang}`)).toBe(true);
    }

    expect(js).toMatch(/PRODUCT_URL\s*=\s*'https?:\/\//);
  });

  it('sets Arabic as the default document language and direction', () => {
    const root = html.match(/<html\b[^>]*>/)?.[0] ?? '';
    expect(root).toContain('lang="ar"');
    expect(root).toContain('dir="rtl"');

    expect(blockOf('ar').match(/<div[^>]*data-lang="ar"[^>]*>/)?.[0]).toContain('dir="rtl"');
    expect(blockOf('en').match(/<div[^>]*data-lang="en"[^>]*>/)?.[0]).toContain('dir="ltr"');
  });

  it('links the terms and privacy pages, which spec 04 shipped', () => {
    for (const lang of LANGS) {
      const footer = blockOf(lang).slice(blockOf(lang).indexOf('<footer'));
      const links = [...footer.matchAll(/href="([^"]+)"/g)].map((match) => match[1]);

      // the pages exist at the app's origin; the footer must point at them, not past them
      expect(links, `${lang} links the terms`).toContain('/legal/terms.html');
      expect(links, `${lang} links privacy`).toContain('/legal/privacy.html');

      // and every in-app link is rewritten by main.js, so none may be a bare relative path
      const anchored = [...footer.matchAll(/<a\b[^>]*href="\/[^"]*"[^>]*>/g)].map((m) => m[0]);
      for (const anchor of anchored) {
        expect(anchor, `${lang}: a root-relative link must carry data-product-link`).toContain(
          'data-product-link',
        );
      }
    }
  });
});
