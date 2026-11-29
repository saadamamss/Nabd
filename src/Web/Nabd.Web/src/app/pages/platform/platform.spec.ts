import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideTestTransloco } from '../../testing/test-transloco';
import { DICTIONARIES } from '../../testing/test-dictionaries';
import { describeApiError } from '../../core/api/api-error';
import { PlatformPage } from './platform';

// P5 spec 09 S2 — the console page. Facts 6–9 of the spec's list:
// 6 the list renders the server's numbers as given, pill = label+icon+colour,
//   totals are the row sum, a disabled row stays readable;
// 7 disable/enable: confirm names the tenant, POST, refetch; 404 → localized
//   not-found + refetch; no optimistic flip before the 204; a 403 changes nothing;
// 8 honesty: the copy states what disable does NOT stop, no impersonation
//   control exists, `identity:tenant_disabled` has its own line;
// 9 parity/RTL: both dictionaries complete, numeric cells stay LTR, the dead
//   `pages.platform.*` keys are gone.

const FLEET = [
  {
    tenantId: 't1',
    name: 'Load Referee',
    locale: 'en',
    isActive: true,
    createdAtUtc: '2026-10-01T10:00:00Z',
    activeAssets: 119,
    activeDevices: 119,
    readings24h: 1200178,
  },
  {
    tenantId: 't2',
    name: 'tenanta',
    locale: 'ar',
    isActive: false,
    createdAtUtc: '2026-10-02T10:00:00Z',
    activeAssets: 2,
    activeDevices: 2,
    readings24h: 0,
  },
];

const FLEET_AFTER_DISABLE = [{ ...FLEET[0], isActive: false }, FLEET[1]];

interface Harness {
  fixture: ComponentFixture<PlatformPage>;
  http: HttpTestingController;
  page: PlatformPage;
  host: HTMLElement;
}

async function setup(): Promise<Harness> {
  TestBed.configureTestingModule({
    imports: [PlatformPage],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      ...provideTestTransloco(),
    ],
  });

  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(PlatformPage);
  fixture.detectChanges();
  http.expectOne('/api/v1/platform/tenants').flush(FLEET);
  await fixture.whenStable();
  fixture.detectChanges();

  return { fixture, http, page: fixture.componentInstance, host: fixture.nativeElement as HTMLElement };
}

function buttons(root: HTMLElement, label: string): HTMLButtonElement[] {
  return [...root.querySelectorAll('button')].filter(
    (button) => button.textContent?.trim() === label,
  ) as HTMLButtonElement[];
}

function dialog(host: HTMLElement): HTMLElement | null {
  return host.querySelector('[role="dialog"]');
}

function pills(host: HTMLElement): string[] {
  return [...host.querySelectorAll('tbody .status')].map((pill) => pill.textContent?.trim() ?? '');
}

describe('PlatformPage', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController, null)?.verify();
  });

  it('renders every row from the server, including a disabled one, and totals equal the row sum', async () => {
    const { host, page } = await setup();

    const text = host.textContent ?? '';
    expect(text).toContain('Load Referee');
    expect(text).toContain('tenanta');

    // the disabled row is fully readable: name, language and its real numbers
    const rows = [...host.querySelectorAll('tbody tr')];
    expect(rows.length).toBe(2);
    expect(rows[1].textContent).toContain('tenanta');
    expect(rows[1].textContent).toContain('العربية');
    expect(rows[1].textContent).toContain('Disabled');

    expect(page.totals()).toEqual({
      tenants: 2,
      disabled: 1,
      assets: 121,
      devices: 121,
      readings: 1200178,
    });
    expect(text).toContain('121');
    expect(text).toContain('1,200,178');
  });

  it('draws the status as label + icon + colour, not colour alone', async () => {
    const { host } = await setup();

    expect(pills(host)).toEqual(['Active', 'Disabled']);

    // an icon per pill, aria-hidden so the label stays the accessible text
    for (const pill of [...host.querySelectorAll('tbody .status')]) {
      const icon = pill.querySelector('svg');
      expect(icon).not.toBeNull();
      expect(icon?.getAttribute('aria-hidden')).toBe('true');
    }
    expect(
      (host.querySelectorAll('tbody .status')[1] as HTMLElement).classList.contains('is-off'),
    ).toBe(true);
  });

  it('keeps the numeric columns numeric-LTR in both layouts', async () => {
    const { host } = await setup();

    const cells = [...host.querySelectorAll('tbody td.is-numeric')];
    expect(cells.length).toBe(6);
    for (const cell of cells) expect(cell.getAttribute('dir')).toBe('ltr');
    // the big number is grouped, not rounded or abbreviated
    expect(cells[2].textContent?.trim()).toBe('1,200,178');
  });

  it('asks before disabling: the dialog names the tenant and nothing leaves the page until confirm', async () => {
    const { host, fixture, page } = await setup();

    buttons(host, 'Disable')[0].click();
    fixture.detectChanges();

    const box = dialog(host);
    expect(box).not.toBeNull();
    expect(box?.textContent).toContain('Disable Load Referee?');
    expect(page.confirmTarget()?.tenantId).toBe('t1');
    // afterEach's verify() proves no POST fired on open
  });

  it('disables through the door and refetches — the row flips only when the server says so', async () => {
    const { host, fixture, http, page } = await setup();

    buttons(host, 'Disable')[0].click();
    fixture.detectChanges();
    buttons(dialog(host)!, 'Disable')[0].click();
    fixture.detectChanges();

    const post = http.expectOne('/api/v1/platform/tenants/t1/disable');
    expect(post.request.method).toBe('POST');

    // no optimistic flip: the POST is in flight and the row is still Active
    expect(page.rows()[0].isActive).toBe(true);
    expect(pills(host)).toEqual(['Active', 'Disabled']);

    post.flush(null);
    const refresh = http.expectOne('/api/v1/platform/tenants');
    expect(page.loading()).toBe(false); // a quiet refetch keeps the table
    refresh.flush(FLEET_AFTER_DISABLE);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.rows()[0].isActive).toBe(false);
    expect(dialog(host)).toBeNull();
    expect(pills(host)).toEqual(['Disabled', 'Disabled']);
  });

  it('enables a disabled row through its own door', async () => {
    const { host, fixture, http, page } = await setup();

    buttons(host, 'Enable')[0].click();
    fixture.detectChanges();
    expect(dialog(host)?.textContent).toContain('Enable tenanta?');

    buttons(dialog(host)!, 'Enable')[0].click();
    fixture.detectChanges();
    http.expectOne('/api/v1/platform/tenants/t2/enable').flush(null);
    http.expectOne('/api/v1/platform/tenants').flush([FLEET[0], { ...FLEET[1], isActive: true }]);
    await fixture.whenStable();

    expect(page.rows()[1].isActive).toBe(true);
  });

  it('answers a vanished tenant with the localized not-found line and refetches the fleet', async () => {
    const { host, fixture, http, page } = await setup();

    buttons(host, 'Disable')[0].click();
    fixture.detectChanges();
    buttons(dialog(host)!, 'Disable')[0].click();
    fixture.detectChanges();

    http
      .expectOne('/api/v1/platform/tenants/t1/disable')
      .flush({ code: 'identity:tenant_not_found' }, { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();

    expect(page.error()?.key).toBe('errors.notFound');
    // the dialog named a row the server no longer has: it closes and the list
    // is asked again instead of keeping a ghost on screen
    expect(dialog(host)).toBeNull();
    http.expectOne('/api/v1/platform/tenants').flush([FLEET[0]]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(host.textContent ?? '').toContain('That item no longer exists in this workspace.');
  });

  it('leaves the row untouched when the door refuses with 403', async () => {
    const { host, fixture, http, page } = await setup();

    buttons(host, 'Disable')[0].click();
    fixture.detectChanges();
    buttons(dialog(host)!, 'Disable')[0].click();
    fixture.detectChanges();

    http
      .expectOne('/api/v1/platform/tenants/t1/disable')
      .flush({ code: 'identity:forbidden' }, { status: 403, statusText: 'Forbidden' });
    fixture.detectChanges();

    expect(page.rows()[0].isActive).toBe(true);
    expect(dialog(host)?.textContent).toContain('Your role does not allow this action.');
    expect(page.busy()).toBe(false);
    // no refetch was fired: verify() in afterEach is the proof
  });

  it('tells the truth about what disable does not stop, and offers no way into a tenant', async () => {
    const { host, fixture } = await setup();

    buttons(host, 'Disable')[0].click();
    fixture.detectChanges();

    const copy = dialog(host)?.textContent ?? '';
    expect(copy).toContain('does not stop ingestion, rules or alerting');
    expect(copy).toContain('15 minutes');

    // K6: enable/disable only — no "open workspace", no impersonation door
    const labels = [...host.querySelectorAll('a, button, th')].map((node) =>
      (node.textContent ?? '').trim().toLowerCase(),
    );
    expect(labels.some((label) => label.includes('open'))).toBe(false);
    expect(labels.some((label) => label.includes('switch'))).toBe(false);
  });

  it('maps identity:tenant_disabled to its own line instead of the raw code', () => {
    const problem = describeApiError(
      new HttpErrorResponse({ error: { code: 'identity:tenant_disabled' }, status: 403 }),
    );
    expect(problem.key).toBe('errors.tenantDisabled');

    const en = DICTIONARIES['en'] as unknown as { errors: { tenantDisabled: string } };
    const ar = DICTIONARIES['ar'] as unknown as { errors: { tenantDisabled: string } };
    expect(en.errors.tenantDisabled).toContain('disabled');
    expect(ar.errors.tenantDisabled).toContain('معطّلة');
  });

  it('renders the empty state and a retryable error surface', async () => {
    TestBed.configureTestingModule({
      imports: [PlatformPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        ...provideTestTransloco(),
      ],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PlatformPage);
    fixture.detectChanges();

    http
      .expectOne('/api/v1/platform/tenants')
      .flush({ code: 'x' }, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();
    fixture.detectChanges();

    const host = fixture.nativeElement as HTMLElement;
    expect(fixture.componentInstance.error()?.key).toBe('errors.unexpected');
    const retry = buttons(host, 'Try again')[0];
    expect(retry).toBeTruthy();

    retry.click();
    http.expectOne('/api/v1/platform/tenants').flush([]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(host.textContent ?? '').toContain('No workspaces on this deployment yet.');
  });

  it('keeps both dictionaries complete and drops the dead stub keys', () => {
    const en = DICTIONARIES['en'] as unknown as Record<string, unknown>;
    const ar = DICTIONARIES['ar'] as unknown as Record<string, unknown>;

    const flatten = (value: unknown, prefix: string): string[] => {
      if (value === null || typeof value !== 'object') return [prefix];
      return Object.entries(value as Record<string, unknown>).flatMap(([key, child]) =>
        flatten(child, prefix ? `${prefix}.${key}` : key),
      );
    };
    const read = (source: Record<string, unknown>, path: string): unknown =>
      path
        .split('.')
        .reduce<unknown>((node, part) => (node as Record<string, unknown> | undefined)?.[part], source);

    const enKeys = flatten(en['platform'], 'platform');
    const arKeys = flatten(ar['platform'], 'platform');
    expect(arKeys.sort()).toEqual(enKeys.sort());
    expect(enKeys.length).toBeGreaterThan(15);
    for (const key of enKeys) {
      expect(typeof read(en, key), `en.${key}`).toBe('string');
      expect(typeof read(ar, key), `ar.${key}`).toBe('string');
    }

    expect(en['pages']).not.toHaveProperty('platform');
    expect(ar['pages']).not.toHaveProperty('platform');
  });
});
