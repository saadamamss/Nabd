import { readFileSync } from 'node:fs';
import { join } from 'node:path';

/**
 * The one-pager is plain Markdown in `docs/launch`. These facts read the real files and the real ledger, so a
 * sentence cannot reach the sheet without a publishable row, the Arabic cannot drift from the English source,
 * and the retired simulator claim cannot come back.
 */

const REPO = join(process.cwd(), '..', '..', '..');
const LAUNCH = join(REPO, 'docs', 'launch');

const en = readFileSync(join(LAUNCH, 'one-pager-en.md'), 'utf8');
const ar = readFileSync(join(LAUNCH, 'one-pager-ar.md'), 'utf8');
const ledger = readFileSync(join(LAUNCH, 'claims.md'), 'utf8');

function normalize(value: string): string {
  return value
    .replace(/<[^>]+>/g, '')
    .replace(/\s+/g, ' ')
    .trim();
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

interface Claim {
  id: string;
  text: string;
}

/** The English format is a claim marker followed by the exact sentence on one line. */
function claimsAfterMarkers(source: string): Claim[] {
  const lines = source.split('\n');
  const claims: Claim[] = [];

  for (let i = 0; i < lines.length; i += 1) {
    const id = lines[i].match(/<!--\s*data-claim:\s*(c-[a-z-]+)\s*-->/)?.[1];
    if (!id) continue;

    let j = i + 1;
    while (j < lines.length && lines[j].trim() === '') j += 1;
    claims.push({ id, text: lines[j]?.trim() ?? '' });
  }

  return claims;
}

interface ArabicBlock {
  id: string;
  en: string;
  ar: string;
}

/** The Arabic format is a claim marker followed by exactly one EN source line and one AR draft line. */
function arabicClaimBlocks(source: string): ArabicBlock[] {
  const lines = source.split('\n');
  const blocks: ArabicBlock[] = [];

  for (let i = 0; i < lines.length; i += 1) {
    const id = lines[i].match(/<!--\s*data-claim:\s*(c-[a-z-]+)\s*-->/)?.[1];
    if (!id) continue;

    const block: string[] = [];
    for (let j = i + 1; j < lines.length && block.length < 2; j += 1) {
      const line = lines[j].trim();
      if (line === '') continue;
      if (line.startsWith('<!--') || line.startsWith('## ')) break;
      block.push(line);
    }

    const enLine = block[0]?.startsWith('**EN source:**') ? block[0] : '';
    const arLine = block[1]?.startsWith('**AR draft:**') ? block[1] : '';
    blocks.push({
      id,
      en: enLine.slice('**EN source:**'.length).trim(),
      ar: arLine.slice('**AR draft:**'.length).trim(),
    });
  }

  return blocks;
}

/**
 * The sheet carries marketing claims (`c-*`). Legal claims (`l-*`) belong on the legal pages, where
 * `legal-copy.spec.ts` asserts the mirror-image fact: every publishable `l-*` row is written there.
 */
function publishableIds(): string[] {
  return [...rows.entries()]
    .filter(
      ([id, row]) =>
        id.startsWith('c-') && (row.status === 'evidence' || row.status === 'draft-ar'),
    )
    .map(([id]) => id)
    .sort();
}

describe('one-pager copy', () => {
  it('follows the blessed section order in the English sheet', () => {
    const sections = [...en.matchAll(/^## (.+)$/gm)].map((match) => match[1].trim());

    expect(sections).toEqual([
      'The problem',
      'What it does',
      'Who it is for',
      'How it works',
      'Price',
      'What we do not claim',
      'Contact',
    ]);

    const arabicSections = [...ar.matchAll(/^## (.+)$/gm)];
    expect(arabicSections).toHaveLength(sections.length);
  });

  it('puts every publishable marketing claim on the sheet exactly once', () => {
    const ids = claimsAfterMarkers(en)
      .map((claim) => claim.id)
      .sort();

    expect(new Set(ids).size, 'a claim is repeated').toBe(ids.length);
    expect(ids).toEqual(publishableIds());
    expect(
      ids.filter((id) => id.startsWith('l-')),
      'legal claims belong on the legal pages',
    ).toEqual([]);
  });

  it('writes every English claim word for word from the ledger', () => {
    for (const claim of claimsAfterMarkers(en)) {
      const row = rows.get(claim.id);
      expect(row, `${claim.id} must have a ledger row`).toBeDefined();
      expect(['evidence', 'draft-ar'], `${claim.id} must be publishable`).toContain(row?.status);
      expect(claim.text, `${claim.id} in English`).toBe(row?.en);
    }
  });

  it('pairs every Arabic claim with its English source and the ledger Arabic cell', () => {
    const blocks = arabicClaimBlocks(ar);
    const englishIds = claimsAfterMarkers(en)
      .map((claim) => claim.id)
      .sort();

    expect(blocks.map((block) => block.id).sort()).toEqual(englishIds);

    for (const block of blocks) {
      const row = rows.get(block.id);
      expect(row, `${block.id} must have a ledger row`).toBeDefined();
      expect(['evidence', 'draft-ar'], `${block.id} must be publishable`).toContain(row?.status);
      expect(block.en, `${block.id} English source`).toBe(row?.en);
      expect(block.ar, `${block.id} Arabic draft`).toBe(row?.ar);
    }
  });

  it('keeps the Arabic file a labelled, line-by-line owner-reviewed worksheet', () => {
    expect(ar).toMatch(/نسخة مراجعة من المالك/);
    expect(ar).toMatch(/Owner-reviewed copy/i);

    const lines = ar
      .split('\n')
      .map((line) => line.trim())
      .filter(Boolean);
    const drafts = lines.filter((line) => line.startsWith('**AR draft:**'));
    const sources = lines.filter((line) => line.startsWith('**EN source:**'));

    expect(drafts.length).toBeGreaterThanOrEqual(15);
    expect(drafts.length).toBe(sources.length);

    for (let i = 0; i < lines.length; i += 1) {
      if (!lines[i].startsWith('**AR draft:**')) continue;
      expect(lines[i - 1], 'every Arabic draft has its English source directly above it').toMatch(
        /^\*\*EN source:\*\*/,
      );
    }
  });

  it('never uses a pending or retired claim', () => {
    for (const source of [en, ar]) {
      const ids = [...source.matchAll(/<!--\s*data-claim:\s*(c-[a-z-]+)\s*-->/g)].map(
        (match) => match[1],
      );
      expect(ids, 'c-data is pending until spec 04 builds the process').not.toContain('c-data');
      expect(ids, 'c-simulator was retired 2026-12-06').not.toContain('c-simulator');
    }

    for (const block of arabicClaimBlocks(ar)) {
      expect(rows.get(block.id)?.status, `${block.id} is pending`).not.toBe('pending');
      expect(rows.get(block.id)?.status, `${block.id} is retired`).not.toBe('retired');
    }
  });

  it('uses no forbidden phrase in either language', () => {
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

    for (const [name, source] of [
      ['English', en],
      ['Arabic', ar],
    ] as const) {
      const text = source.replace(/<!--[\s\S]*?-->/g, ' ');
      for (const pattern of forbidden) {
        expect(text, `${name} contains forbidden ${String(pattern)}`).not.toMatch(pattern);
      }
    }
  });

  it('publishes no price figure', () => {
    for (const source of [en, ar]) {
      expect(source).not.toMatch(/\$\s?\d|EGP|\bper asset\b|\/\s?(?:month|mo)\b/i);
    }
  });

  it('keeps the English sheet inside a one-page word budget', () => {
    const words = en
      .replace(/<!--[\s\S]*?-->/g, ' ')
      .replace(/[#*_`>|-]/g, ' ')
      .split(/\s+/)
      .filter(Boolean);

    expect(words.length).toBeLessThan(600);
  });

  it('waits for spec 04 before linking terms or privacy', () => {
    for (const source of [en, ar]) {
      expect(source).not.toMatch(/\]\([^)]*(?:terms|privacy|legal)/i);
    }
  });
});
