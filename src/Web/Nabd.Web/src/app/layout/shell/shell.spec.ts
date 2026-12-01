import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { provideTestTransloco } from '../../testing/test-transloco';
import { AuthService } from '../../core/auth/auth.service';
import { Shell } from './shell';

@Component({ template: '' })
class Dummy {}

const STAFF_SESSION = {
  user: {
    userId: 'u2',
    tenantId: null,
    email: 'owner@nabd.test',
    role: 'platform_admin',
    locale: 'en',
    displayName: 'Owner',
  },
  accessToken: 'access-2',
};

function session(role: string, displayName: string | null = null) {
  return {
    user: {
      userId: 'u1',
      tenantId: 't1',
      email: 'admin@nabd.test',
      role,
      locale: 'en',
      displayName,
    },
    accessToken: 'access-1',
  };
}

describe('Shell', () => {
  let auth: AuthService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [Shell],
      providers: [
        provideRouter([
          { path: 'platform', component: Dummy, children: [{ path: 'users', component: Dummy }] },
          { path: 'overview', component: Dummy },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        ...provideTestTransloco(),
      ],
    });

    auth = TestBed.inject(AuthService);
    http = TestBed.inject(HttpTestingController);
    sessionStorage.clear();
  });

  afterEach(() => http.verify());

  it('renders the tenant name fetched with the token tenant id', async () => {
    auth.apply(session('admin'));

    const fixture = TestBed.createComponent(Shell);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    http
      .expectOne('/api/v1/tenants/t1')
      .flush({ tenantId: 't1', name: 'Cold Chain Co', isActive: true });

    await fixture.whenStable();
    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Cold Chain Co');
  });

  it('a failed tenant read degrades to the product name, never a blank topbar', async () => {
    auth.apply(session('admin'));

    const fixture = TestBed.createComponent(Shell);
    fixture.detectChanges();
    await fixture.whenStable();

    http
      .expectOne('/api/v1/tenants/t1')
      .flush({ code: 'identity:not_found' }, { status: 404, statusText: 'Not Found' });

    await fixture.whenStable();
    fixture.detectChanges();

    const topbar = (fixture.nativeElement as HTMLElement).querySelector('.topbar');
    expect(topbar?.textContent).toContain('Nabd');
  });

  it('shows the signed-in name from the login snapshot, falling back to the email', async () => {
    auth.apply(session('admin', 'Ada Admin'));

    const fixture = TestBed.createComponent(Shell);
    fixture.detectChanges();
    await fixture.whenStable();
    http.expectOne('/api/v1/tenants/t1').flush({ tenantId: 't1', name: 'Co', isActive: true });
    await fixture.whenStable();
    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Ada Admin');

    auth.apply(session('admin', null));
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('admin@nabd.test');
  });

  it('T7.4 a staff session loads no tenant and shows exactly the four staff nav items', async () => {
    auth.apply({
      user: {
        userId: 'u2',
        tenantId: null,
        email: 'owner@nabd.test',
        role: 'platform_admin',
        locale: 'en',
        displayName: 'Owner',
      },
      accessToken: 'access-2',
    });

    const fixture = TestBed.createComponent(Shell);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const links = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('.nav-link'),
    ).map((link) => link.textContent?.trim());

    // No tenant in the snapshot means no tenant request at all — afterEach's
    // verify() is the second proof: an unflushed request would fail it.
    expect(links).toEqual(['Platform', 'Platform users', 'Platform admins', 'Platform settings']);
  });

  it('a staff brand returns to the console, never to the customer overview', async () => {
    auth.apply(STAFF_SESSION);

    const fixture = TestBed.createComponent(Shell);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const brand = (fixture.nativeElement as HTMLElement).querySelector('.brand');
    expect(brand?.getAttribute('href')).toBe('/platform');
  });

  it('the Platform item is active only on /platform, not on its children', async () => {
    auth.apply(STAFF_SESSION);

    const fixture = TestBed.createComponent(Shell);
    fixture.detectChanges();
    await fixture.whenStable();

    const router = TestBed.inject(Router);
    await router.navigateByUrl('/platform/users');
    fixture.detectChanges();

    const link = (label: string) =>
      Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.nav-link')).find(
        (item) => item.textContent?.trim() === label,
      ) as HTMLElement;

    expect(link('Platform').classList.contains('is-active')).toBe(false);
    expect(link('Platform users').classList.contains('is-active')).toBe(true);
  });

  it('shows Platform only to platform_admin', async () => {
    auth.apply(session('admin'));

    const fixture = TestBed.createComponent(Shell);
    fixture.detectChanges();
    await fixture.whenStable();
    http
      .expectOne('/api/v1/tenants/t1')
      .flush({ tenantId: 't1', name: 'Co', isActive: true });
    await fixture.whenStable();
    fixture.detectChanges();

    const links = () =>
      Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.nav-link')).map(
        (link) => link.textContent?.trim(),
      );

    expect(links()).toContain('Overview');
    expect(links()).not.toContain('Platform');
  });
});
