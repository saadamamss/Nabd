import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { provideTestTransloco } from '../../testing/test-transloco';
import { PlatformUserRow } from '../../core/api/platform.service';
import { PlatformUsersPage } from './platform-users';

const FLEET = [
  {
    tenantId: 't1',
    name: 'Load Referee',
    locale: 'en',
    isActive: true,
    createdAtUtc: '2026-10-01T10:00:00Z',
    activeAssets: 1,
    activeDevices: 1,
    readings24h: 10,
  },
  {
    tenantId: 't2',
    name: 'tenanta',
    locale: 'ar',
    isActive: true,
    createdAtUtc: '2026-10-02T10:00:00Z',
    activeAssets: 2,
    activeDevices: 2,
    readings24h: 0,
  },
];

const ROWS: PlatformUserRow[] = [
  {
    userId: 'u1',
    tenantId: 't1',
    tenantName: 'Load Referee',
    email: 'ada@t1.test',
    displayName: 'Ada',
    locale: 'en',
    role: 'tenant_admin',
    createdAt: '2026-10-01T10:00:00Z',
  },
  {
    userId: 'u2',
    tenantId: 't2',
    tenantName: 'tenanta',
    email: 'bilal@t2.test',
    displayName: 'Bilal',
    locale: 'ar',
    role: 'viewer',
    createdAt: '2026-10-02T10:00:00Z',
  },
];

interface Harness {
  fixture: ComponentFixture<PlatformUsersPage>;
  http: HttpTestingController;
  page: PlatformUsersPage;
  host: HTMLElement;
}

async function setup(): Promise<Harness> {
  TestBed.configureTestingModule({
    imports: [PlatformUsersPage],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      ...provideTestTransloco(),
    ],
  });

  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(PlatformUsersPage);
  fixture.detectChanges();

  http.expectOne('/api/v1/platform/users?limit=200&offset=0').flush({ items: ROWS, total: 5 });
  http.expectOne('/api/v1/platform/tenants').flush(FLEET);

  await fixture.whenStable();
  fixture.detectChanges();

  return { fixture, http, page: fixture.componentInstance, host: fixture.nativeElement as HTMLElement };
}

describe('PlatformUsersPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  it('T7.7 renders rows from two workspaces and says how much of the fleet is shown', async () => {
    const { host } = await setup();

    const rows = [...host.querySelectorAll('tbody tr')];
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).toContain('ada@t1.test');
    expect(rows[0].textContent).toContain('Load Referee');
    expect(rows[1].textContent).toContain('bilal@t2.test');
    expect(rows[1].textContent).toContain('tenanta');

    // `total` is the door's count, not the page length: 2 rows, 5 accounts.
    expect(host.textContent).toContain('2 of 5');
  });

  it('the tenant filter is fed by the fleet read and narrows the table without a new request', async () => {
    const { fixture, host, page } = await setup();

    expect(page.filterOptions().map((option) => option.labelKey ?? option.label)).toEqual([
      'platform.users.allTenants',
      'Load Referee',
      'tenanta',
    ]);

    page.tenantFilter.set('t2');
    fixture.detectChanges();

    expect([...host.querySelectorAll('tbody tr')].length).toBe(1);
    expect(host.textContent).toContain('bilal@t2.test');
    expect(host.textContent).toContain('1 of 5');
    // afterEach's verify() proves the filter did not ask the server anything
  });

  it('offers viewer and tenant_admin only — the staff role is not a choice here', async () => {
    const { page } = await setup();

    expect(page.roleOptions.map((option) => option.value)).toEqual(['viewer', 'tenant_admin']);
  });

  it('creates in the chosen workspace through the platform door', async () => {
    const { fixture, http, page } = await setup();

    page.openCreate();
    fixture.detectChanges();
    page.form.patchValue({
      tenant: 't2',
      email: 'new@t2.test',
      displayName: 'New Person',
      role: 'tenant_admin',
      locale: 'ar',
      password: 'long-enough',
    });

    page.create();
    fixture.detectChanges();

    const post = http.expectOne('/api/v1/platform/users/t2');
    expect(post.request.method).toBe('POST');
    expect(post.request.body).toEqual({
      email: 'new@t2.test',
      displayName: 'New Person',
      roleCode: 'tenant_admin',
      password: 'long-enough',
      locale: 'ar',
    });

    post.flush({ userId: 'u3', tenantId: 't2', email: 'new@t2.test', role: 'tenant_admin', locale: 'ar' });
    // the server's list stays the truth: the dialog closes and the table refetches
    http.expectOne('/api/v1/platform/users?limit=200&offset=0').flush({ items: ROWS, total: 6 });
    fixture.detectChanges();

    expect(page.creating()).toBe(false);
  });

  it('a refused role change reverts the select and names the refusal', async () => {
    const { fixture, http, page } = await setup();

    page.changeRole(ROWS[0], 'viewer');
    fixture.detectChanges();
    expect(page.rows()[0].role).toBe('viewer'); // painted while in flight

    const patch = http.expectOne('/api/v1/platform/users/t1/u1/role');
    expect(patch.request.method).toBe('PATCH');
    expect(patch.request.body).toEqual({ role: 'viewer' });
    patch.flush({ code: 'identity:last_admin' }, { status: 409, statusText: 'Conflict' });

    // the refusal must not leave a value the door rejected on screen
    expect(page.rows()[0].role).toBe('tenant_admin');
    expect(page.error()?.key).toBe('errors.lastAdmin');

    http.expectOne('/api/v1/platform/users?limit=200&offset=0').flush({ items: ROWS, total: 5 });
  });

  it('asks before deleting, then removes through the door and refetches', async () => {
    const { fixture, host, http, page } = await setup();

    page.removeTarget.set(ROWS[1]);
    fixture.detectChanges();
    expect(page.removeTarget()?.email).toBe('bilal@t2.test');

    page.remove(ROWS[1]);
    fixture.detectChanges();

    const call = http.expectOne('/api/v1/platform/users/t2/u2');
    expect(call.request.method).toBe('DELETE');
    call.flush(null, { status: 204, statusText: 'No Content' });

    http.expectOne('/api/v1/platform/users?limit=200&offset=0').flush({ items: [ROWS[0]], total: 4 });
    fixture.detectChanges();

    expect(page.removeTarget()).toBeNull();
    expect(host.querySelector('[role="dialog"]')).toBeNull();
  });
});
