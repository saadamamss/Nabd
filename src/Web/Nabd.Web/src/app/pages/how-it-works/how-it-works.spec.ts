import { readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { provideTestTransloco } from '../../testing/test-transloco';
import { DICTIONARIES } from '../../testing/test-dictionaries';
import { routes } from '../../app.routes';
import { Shell } from '../../layout/shell/shell';
import { HowItWorksPage, WALKTHROUGH } from './how-it-works';

function configure(authenticated = false): void {
  TestBed.configureTestingModule({
    imports: [HowItWorksPage],
    providers: [
      provideRouter([]),
      ...provideTestTransloco(),
      // The page reads the session's boolean; the language switch reads the
      // user's locale. No HTTP surface is involved in either.
      {
        provide: AuthService,
        useValue: { isAuthenticated: signal(authenticated), user: signal(null) },
      },
    ],
  });
}

async function render(): Promise<ComponentFixture<HowItWorksPage>> {
  const fixture = TestBed.createComponent(HowItWorksPage);
  await fixture.whenStable();
  fixture.detectChanges();
  return fixture;
}

function host(fixture: ComponentFixture<HowItWorksPage>): HTMLElement {
  return fixture.nativeElement as HTMLElement;
}

function text(fixture: ComponentFixture<HowItWorksPage>): string {
  return host(fixture).textContent ?? '';
}

/** Flatten a dictionary subtree to `key → sentence`, so parity is a set fact. */
function flatten(value: unknown, prefix = ''): Record<string, string> {
  if (value !== null && typeof value === 'object') {
    return Object.entries(value as Record<string, unknown>).reduce<Record<string, string>>(
      (all, [key, child]) =>
        Object.assign(all, flatten(child, prefix.length === 0 ? key : `${prefix}.${key}`)),
      {},
    );
  }
  return { [prefix]: String(value) };
}

describe('HowItWorksPage', () => {
  beforeEach(() => {
    localStorage.clear();
    document.documentElement.removeAttribute('dir');
    document.documentElement.removeAttribute('lang');
  });

  it('S2.1 is an anonymous top-level page, never a child of the authenticated shell', () => {
    const route = routes.find((candidate) => candidate.path === 'how-it-works');

    expect(route?.component).toBe(HowItWorksPage);
    expect(route?.canActivate).toBeUndefined();

    const shell = routes.find((candidate) => candidate.component === Shell);
    expect(shell?.children?.some((child) => child.path === 'how-it-works')).toBe(false);
  });

  it('S2.2 renders the three concept steps in the order a workspace meets them', async () => {
    configure();
    const fixture = await render();

    const headings = Array.from(host(fixture).querySelectorAll('.step h3')).map((item) =>
      item.textContent?.trim(),
    );

    expect(headings).toEqual([
      'Add what you monitor',
      'Set the limits that matter',
      'See everything in one place',
    ]);
    expect(text(fixture)).toContain('How Nabd works');
  });

  it('S2.3 has one h1 and the language switch mirrors the whole page', async () => {
    configure();
    const fixture = await render();

    expect(host(fixture).querySelectorAll('h1').length).toBe(1);

    (host(fixture).querySelector('.locale-toggle') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(document.documentElement.getAttribute('lang')).toBe('ar');
    expect(document.documentElement.getAttribute('dir')).toBe('rtl');
    expect(text(fixture)).toContain('كيف يعمل نبض');
  });

  it('S5.1 describes the kit honestly: scope line, four steps, three fixes, both languages', async () => {
    configure();
    const fixture = await render();

    const scope = host(fixture).querySelector('.kit-scope')?.textContent ?? '';
    expect(scope).toContain('set up with you during the pilot');
    expect(host(fixture).querySelectorAll('.kit-list li').length).toBe(4);
    expect(host(fixture).querySelectorAll('.kit-steps li').length).toBe(4);
    expect(host(fixture).querySelectorAll('.kit-fixes tbody tr').length).toBe(3);

    const en = flatten(DICTIONARIES.en['guide']);
    const ar = flatten(DICTIONARIES.ar['guide']);
    for (const key of Object.keys(en).filter((name) => name.startsWith('kit.'))) {
      expect(en[key]?.trim().length, `empty EN kit copy at ${key}`).toBeGreaterThan(0);
      expect(ar[key]?.trim().length, `empty AR kit copy at ${key}`).toBeGreaterThan(0);
    }

    (host(fixture).querySelector('.locale-toggle') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();

    const arScope = host(fixture).querySelector('.kit-scope')?.textContent ?? '';
    expect(arScope).toContain('خلال التجربة');
  });

  it('S4.1 ships all seven screenshot files, each a PNG under the size ceiling', () => {
    expect(WALKTHROUGH.length).toBe(7);

    for (const step of WALKTHROUGH) {
      const file = join(process.cwd(), 'public', 'guide', step.image);
      const bytes = readFileSync(file);

      expect(bytes.subarray(1, 4).toString('ascii'), `${step.image} is not a PNG`).toBe('PNG');
      expect(statSync(file).size, `${step.image} is over 250 KB`).toBeLessThanOrEqual(250 * 1024);
    }
  });

  it('S4.2 draws every step with a picture, alt text and a caption', async () => {
    configure();
    const fixture = await render();

    const steps = Array.from(host(fixture).querySelectorAll('.walkthrough-step'));
    expect(steps.length).toBe(7);

    for (const step of steps) {
      const image = step.querySelector('img') as HTMLImageElement;
      const caption = step.querySelector('figcaption')?.textContent?.trim() ?? '';

      expect(image.getAttribute('src')).toMatch(/^\/guide\/\d\d-[a-z-]+\.png$/);
      expect(image.getAttribute('alt')?.trim().length).toBeGreaterThan(0);
      expect(image.getAttribute('width')).toBe('1440');
      expect(image.getAttribute('height')).toBe('900');
      expect(caption.length).toBeGreaterThan(0);
    }
  });

  it('S6.1 offers sign-in to a visitor, and to nobody who already has a session', async () => {
    configure(false);
    const visitor = await render();
    expect(host(visitor).querySelectorAll('a[href="/login"]').length).toBe(2);
    TestBed.resetTestingModule();

    configure(true);
    const session = await render();
    expect(host(session).querySelectorAll('a[href="/login"]').length).toBe(0);
    expect(text(session)).not.toContain('Sign in');
  });

  it('S3.1 answers twelve real questions, each with a sentence in both languages', async () => {
    configure();
    const fixture = await render();

    expect(host(fixture).querySelectorAll('details.faq-item').length).toBe(12);

    const en = flatten(DICTIONARIES.en['guide']);
    const ar = flatten(DICTIONARIES.ar['guide']);
    for (const key of Object.keys(en).filter((name) => name.startsWith('faq.'))) {
      expect(en[key]?.trim().length, `empty EN answer at ${key}`).toBeGreaterThan(0);
      expect(ar[key]?.trim().length, `empty AR answer at ${key}`).toBeGreaterThan(0);
    }
    expect(text(fixture)).toContain('What counts as an alert?');
  });

  it('S2.4 the guide copy names no developer tool in either language, and both have every key', () => {
    const en = flatten(DICTIONARIES.en['guide']);
    const ar = flatten(DICTIONARIES.ar['guide']);

    expect(Object.keys(ar).sort()).toEqual(Object.keys(en).sort());

    // The simulator is internal: no customer sentence may mention it or its wire.
    const forbidden =
      /\b(dotnet|mqtt|broker|payload|repo|sdk|cli|simulator|firmware|ssid|gpio|tls)\b|tenant id|nabd-setup|\b1883\b|\b8883\b|محاكي/i;
    for (const sentence of [...Object.values(en), ...Object.values(ar)]) {
      expect(sentence, `forbidden developer term in: ${sentence}`).not.toMatch(forbidden);
    }
  });
});
