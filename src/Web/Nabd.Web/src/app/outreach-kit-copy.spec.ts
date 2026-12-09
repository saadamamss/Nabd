import { readFileSync } from 'node:fs';
import { join } from 'node:path';

/**
 * P7 spec 06 S2 — the outreach kit is the first thing a stranger reads from us, and it is plain Markdown in
 * `docs/launch`. These facts bind every product sentence to a publishable ledger row and keep the Arabic a mirror
 * of its English source. A message is ONE artifact, so the two blocks are compared whole (spec 06 F7), not line
 * under line the way the one-pager's claim table is.
 */

const REPO = join(process.cwd(), '..', '..', '..');
const LAUNCH = join(REPO, 'docs', 'launch');

const kit = readFileSync(join(LAUNCH, 'outreach-kit.md'), 'utf8');
const ledger = readFileSync(join(LAUNCH, 'claims.md'), 'utf8');

function normalize(value: string): string {
  return value
    .replace(/<[^>]+>/g, '')
    .replace(/\s+/g, ' ')
    .trim();
}

/** id -> status, read from the ledger's real table (the same shape the one-pager test parses). */
const status = new Map<string, string>();
for (const line of ledger.split('\n')) {
  if (!line.startsWith('| `')) continue;
  const cells = line.split('|').map(normalize);
  status.set(cells[1].replaceAll('`', ''), cells[6].replaceAll('`', ''));
}

const start = kit.indexOf('<!-- first-message:start -->');
const end = kit.indexOf('<!-- first-message:end -->');
const block = kit.slice(start, end);

const arAt = block.indexOf('**AR draft');
const enPart = block.slice(0, arAt);
const arPart = block.slice(arAt);

/** The claim ids in document order. */
function claimIds(text: string): string[] {
  return [...text.matchAll(/<!--\s*data-claim:\s*(c-[a-z-]+)\s*-->/g)].map((m) => m[1]);
}

/** The message itself: blank lines, block labels and claim comments are scaffolding, not message. */
function messageLines(text: string): string[] {
  return text
    .split('\n')
    .map((line) => line.trim())
    .filter(
      (line) =>
        line !== '' &&
        !line.startsWith('**EN source') &&
        !line.startsWith('**AR draft') &&
        !line.startsWith('<!--'),
    );
}

function links(text: string): string[] {
  return [...text.matchAll(/https?:\/\/[^\s)\]]+|\/signup\?lang=ar/g)].map((m) => m[0]);
}

describe('the outreach kit', () => {
  it('is delimited, so the test reads the message and not the prose around it', () => {
    expect(start, 'the first-message block opens').toBeGreaterThanOrEqual(0);
    expect(end, 'the first-message block closes after it opens').toBeGreaterThan(start);
    expect(arAt, 'the block names its Arabic draft').toBeGreaterThan(0);
  });

  it('makes no claim that is not an evidence row', () => {
    const ids = claimIds(block);
    expect(ids.length, 'the message makes at least one claim').toBeGreaterThan(0);
    for (const id of ids) {
      expect(status.get(id), `${id} is a ledger row`).toBeDefined();
      expect(status.get(id), `${id} is publishable as written`).toBe('evidence');
    }
  });

  it('never uses the retired simulator sentence', () => {
    expect(kit).not.toContain('c-simulator');
  });

  it('the Arabic mirrors the English: same claims, in the same order, in the same line count', () => {
    expect(claimIds(arPart)).toEqual(claimIds(enPart));
    expect(messageLines(arPart).length).toBe(messageLines(enPart).length);
  });

  it('is five lines or fewer per language, with exactly one identical link', () => {
    expect(messageLines(enPart).length).toBeLessThanOrEqual(5);
    expect(messageLines(arPart).length).toBeLessThanOrEqual(5);
    expect(links(enPart)).toEqual(['/signup?lang=ar']);
    expect(links(arPart)).toEqual(['/signup?lang=ar']);
  });
});
