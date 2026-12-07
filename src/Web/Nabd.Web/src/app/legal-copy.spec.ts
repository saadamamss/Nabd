import { readFileSync } from 'node:fs';
import { join } from 'node:path';

/**
 * The legal pages are buildless static HTML under `public/legal`, served at `/legal/*.html` by the same
 * origin as the product. These facts read the real files: a sentence cannot reach the page without a
 * publishable `docs/launch/claims.md` row, and the page cannot claim a process that does not exist yet.
 */

const PUBLIC = join(process.cwd(), 'public', 'legal');
const REPO = join(process.cwd(), '..', '..', '..');
const LEDGER = join(REPO, 'docs', 'launch', 'claims.md');

const PAGES = ['terms', 'privacy'] as const;
type Page = (typeof PAGES)[number];
const LANGS = ['ar', 'en'] as const;
type Lang = (typeof LANGS)[number];

const ledger = readFileSync(LEDGER, 'utf8');
const files = Object.fromEntries(
  PAGES.map((page) => [page, readFileSync(join(PUBLIC, `${page}.html`), 'utf8')]),
) as Record<Page, string>;

/** Spec 04 D3: the four entity values are the owner's, and the banner tracks them. */
const PLACEHOLDER = /\[(?:ENTITY NAME|ADDRESS|EMAIL|JURISDICTION)\]/;
/** Spec 04 D4: the one remaining sentence waits for S4, where its process is built. */
const RESERVED_CLAIMS = ['l-export'];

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
  evidence: string;
  status: string;
}

const rows = new Map<string, LedgerRow>();
for (const line of ledger.split('\n')) {
  if (!line.startsWith('| `')) continue;
  const cells = line.split('|').map((cell) => normalize(cell));
  rows.set(cells[1].replaceAll('`', ''), {
    en: cells[2],
    ar: cells[3],
    evidence: cells[4],
    status: cells[6].replaceAll('`', ''),
  });
}

function sectionOf(page: Page, lang: Lang): { open: string; body: string } {
  const matches = [
    ...files[page].matchAll(/<section[^>]*data-lang="(ar|en)"[^>]*>([\s\S]*?)<\/section>/g),
  ];
  const found = matches.find((match) => match[1] === lang);
  expect(found, `${page}.html has a ${lang} section`).toBeDefined();
  return { open: found?.[0].slice(0, found[0].indexOf('>') + 1) ?? '', body: found?.[2] ?? '' };
}

function claimsIn(body: string): { id: string; text: string }[] {
  return [...body.matchAll(/<p[^>]*data-claim="([^"]+)"[^>]*>([\s\S]*?)<\/p>/g)].map((match) => ({
    id: match[1],
    text: normalize(match[2]),
  }));
}

describe('legal pages copy', () => {
  it('S1.1 carries an Arabic and an English section, each with its own lang and dir', () => {
    for (const page of PAGES) {
      for (const lang of LANGS) {
        const { open } = sectionOf(page, lang);
        expect(open, `${page} ${lang} lang`).toContain(`lang="${lang}"`);
        expect(open, `${page} ${lang} dir`).toContain(`dir="${lang === 'ar' ? 'rtl' : 'ltr'}"`);
      }
    }
  });

  it('S1.2 is well-formed enough to read: every element it opens, it closes', () => {
    for (const page of PAGES) {
      for (const tag of ['h1', 'h2', 'p', 'section', 'div', 'a', 'span', 'strong']) {
        const opened = files[page].match(new RegExp(`<${tag}\\b`, 'g'))?.length ?? 0;
        const closed = files[page].match(new RegExp(`</${tag}>`, 'g'))?.length ?? 0;
        expect(closed, `${page} <${tag}> balance`).toBe(opened);
      }
    }
  });

  it('S1.3 shows the DRAFT banner exactly while a placeholder remains', () => {
    for (const page of PAGES) {
      const source = files[page];
      const banners = source.match(/data-draft-banner/g) ?? [];
      expect(banners.length, `${page} banner count`).toBe(PLACEHOLDER.test(source) ? 1 : 0);
    }
  });

  it('S1.4 writes every claim word for word from a publishable ledger row', () => {
    for (const page of PAGES) {
      const claimed = LANGS.flatMap((lang) => claimsIn(sectionOf(page, lang).body));
      expect(claimed.length, `${page} claims something`).toBeGreaterThan(0);

      for (const lang of LANGS) {
        for (const { id, text } of claimsIn(sectionOf(page, lang).body)) {
          const row = rows.get(id);
          expect(row, `${id} must have a ledger row`).toBeDefined();
          expect(text, `${id} in ${lang}`).toBe(lang === 'ar' ? row?.ar : row?.en);
        }
      }

      for (const { id } of claimed) {
        const row = rows.get(id);
        expect(row?.status, `${id} is publishable`).not.toBe('pending');
        expect(row?.status, `${id} is publishable`).not.toBe('retired');
        expect(row?.evidence, `${id} names evidence true today`).not.toMatch(/none today|^—+$/i);
        expect((row?.evidence ?? '').length, `${id} evidence is a pointer`).toBeGreaterThan(40);
      }
    }
  });

  it('S1.5 uses no forbidden phrase in either language', () => {
    for (const page of PAGES) {
      const text = textOf(files[page]);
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
        // The simulator stays internal and no CLI reaches a customer surface (owner's rulings).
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
        expect(text, `${page} forbidden: ${String(pattern)}`).not.toMatch(pattern);
      }
    }
  });

  it('S1.6 names the one real cookie and no other', () => {
    for (const lang of LANGS) {
      const sentence = claimsIn(sectionOf('privacy', lang).body).find((claim) => claim.id === 'l-cookie');
      expect(sentence, `l-cookie is written in ${lang}`).toBeDefined();
      expect(sentence?.text).toContain('nabd_refresh');
      expect(sentence?.text).not.toMatch(/nabd_access|nabd_session|nabd_token/);
    }

    const names = new Set(files.privacy.match(/nabd_[a-z_]+/g) ?? []);
    expect([...names]).toEqual(['nabd_refresh']);
    expect(files.privacy).not.toMatch(/\b_ga\b|\b_gid\b|\b_fbp\b|document\.cookie/);
  });

  it('S1.7 makes no external request and runs no script', () => {
    for (const page of PAGES) {
      const source = files[page];
      const links = [...source.matchAll(/(?:href|src)="([^"]*)"/g)].map((match) => match[1]);
      expect(links.length, `${page} links something`).toBeGreaterThan(0);

      for (const link of links) {
        expect(link, `${page} link ${link}`).not.toMatch(/^(?:[a-z]+:)?\/\//i);
        expect(link, `${page} link ${link}`).toMatch(/^(?:mailto:|[a-z0-9-]+\.html$)/i);
      }

      expect(source).not.toMatch(/<script\b/i);
      expect(source).not.toMatch(/@import\s+url\(/i);
      expect(source).not.toMatch(/\bfetch\s*\(|XMLHttpRequest|sendBeacon/);
    }
  });

  it('S1.8 carries every publishable legal claim on one of the pages', () => {
    const written = new Set(
      PAGES.flatMap((page) =>
        LANGS.flatMap((lang) => claimsIn(sectionOf(page, lang).body).map((claim) => claim.id)),
      ),
    );

    const publishable = [...rows.entries()]
      .filter(
        ([id, row]) => id.startsWith('l-') && (row.status === 'evidence' || row.status === 'draft-ar'),
      )
      .map(([id]) => id)
      .sort();

    expect(publishable.length, 'the ledger has legal rows to place').toBeGreaterThan(0);
    expect([...written].filter((id) => id.startsWith('l-')).sort()).toEqual(publishable);
  });

  it('S1.9 states what is live — retention and erasure — and leaves export unwritten', () => {
    for (const page of PAGES) {
      const source = files[page];
      const text = textOf(source);

      for (const id of RESERVED_CLAIMS) {
        expect(source, `${page} must not claim ${id} yet`).not.toContain(`data-claim="${id}"`);
      }

      // The retention sentence and the erasure sentence are live; both live on privacy only.
      const onPrivacy = page === 'privacy';
      expect(source.includes('data-claim="l-retention"'), `${page} carries the retention claim`).toBe(
        onPrivacy,
      );
      expect(/\b180\b/.test(text), `${page} states the policy's period`).toBe(onPrivacy);
      expect(source.includes('data-claim="l-erasure"'), `${page} carries the erasure claim`).toBe(
        onPrivacy,
      );
      expect(text, `${page} states no export turnaround yet`).not.toMatch(/\b30 days\b/);
      expect(text, `${page} reuses no marketing claim`).not.toMatch(/data-claim="c-/);

      const dataSentence = 'Your data is yours: export and delete on request.';
      expect(text, `${page} does not promise export or deletion yet`).not.toContain(dataSentence);
    }
  });
});
