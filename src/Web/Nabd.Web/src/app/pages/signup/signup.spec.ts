import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import {
  ActivatedRoute,
  convertToParamMap,
  provideRouter,
  Router,
} from '@angular/router';
import { provideTestTransloco } from '../../testing/test-transloco';
import { NoticeService } from '../../core/ui/notice.service';
import { routes } from '../../app.routes';
import { SignupPage } from './signup';

const SESSION = {
  user: {
    userId: 'u1',
    tenantId: 't1',
    email: 'a@b.test',
    role: 'admin',
    locale: 'en',
  },
  accessToken: 'access-1',
};

function configure(lang: 'ar' | 'en' | null = null): void {
  TestBed.configureTestingModule({
    imports: [SignupPage],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      ...provideTestTransloco(),
      {
        provide: ActivatedRoute,
        useValue: {
          snapshot: {
            queryParamMap: convertToParamMap(lang ? { lang } : {}),
          },
        },
      },
    ],
  });
}

/** Fill the form with values a stranger would type. */
function fill(page: SignupPage): void {
  page.form.setValue({
    name: 'My Cold Room',
    displayName: 'Mona',
    email: 'mona@cold.test',
    password: 'secret-1',
  });
}

describe('SignupPage', () => {
  let http: HttpTestingController;
  let router: Router;

  beforeEach(() => {
    localStorage.clear();
    document.documentElement.removeAttribute('dir');
    document.documentElement.removeAttribute('lang');
  });

  afterEach(() => http.verify());

  it('S1.1 an invalid form makes no HTTP call', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();

    fixture.componentInstance.submit();

    expect(fixture.componentInstance.form.invalid).toBe(true);
    expect(fixture.componentInstance.submitting()).toBe(false);
  });

  it('S1.2 a valid submit posts the derived slug and the URL locale', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);
    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();
    fill(fixture.componentInstance);
    fixture.componentInstance.submit();

    const request = http.expectOne('/api/v1/tenants');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({
      name: 'My Cold Room',
      slug: 'my-cold-room',
      adminEmail: 'mona@cold.test',
      adminDisplayName: 'Mona',
      adminPassword: 'secret-1',
      adminLocale: 'en',
    });
    request.flush({ tenant: { tenantId: 't1' }, adminUser: { userId: 'u1' } });

    // Creating is one door; the session is the next one (D3).
    http.expectOne('/api/v1/auth/login').flush(SESSION);
  });

  it('S1.3 success signs in with the same credentials and lands on /overview', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();
    fill(fixture.componentInstance);
    fixture.componentInstance.submit();

    http
      .expectOne('/api/v1/tenants')
      .flush({ tenant: { tenantId: 't1' }, adminUser: { userId: 'u1' } });

    const login = http.expectOne('/api/v1/auth/login');
    expect(login.request.body).toEqual({ email: 'mona@cold.test', password: 'secret-1' });
    login.flush(SESSION);

    expect(navigate).toHaveBeenCalledWith('/overview');
  });

  it('S1.4 create ok + sign-in refused: no second create, /login carries the notice', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const notices = TestBed.inject(NoticeService);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();
    fill(fixture.componentInstance);
    fixture.componentInstance.submit();

    // One create only — the tenant exists now; a retry would refuse as taken.
    http
      .expectOne('/api/v1/tenants')
      .flush({ tenant: { tenantId: 't1' }, adminUser: { userId: 'u1' } });
    http
      .expectOne('/api/v1/auth/login')
      .flush({ code: 'identity:invalid_credentials' }, { status: 401, statusText: 'Unauthorized' });

    expect(navigate).toHaveBeenCalledWith('/login');
    expect(notices.notices().map((notice) => notice.key)).toContain('signup.workspaceReady');
  });

  it('S1.5 a taken email renders the mapped line and keeps the typed values', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();
    const page = fixture.componentInstance;
    fill(page);
    page.submit();

    http
      .expectOne('/api/v1/tenants')
      .flush({ code: 'identity:email_taken' }, { status: 409, statusText: 'Conflict' });

    expect(page.errorKey()).toBe('errors.emailTaken');
    expect(page.form.getRawValue()).toEqual({
      name: 'My Cold Room',
      displayName: 'Mona',
      email: 'mona@cold.test',
      password: 'secret-1',
    });
    expect(page.submitting()).toBe(false);
  });

  it('S1.6 a slug collision retries once with a suffix, then succeeds', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();
    fill(fixture.componentInstance);
    fixture.componentInstance.submit();

    http
      .expectOne('/api/v1/tenants')
      .flush({ code: 'identity:slug_taken' }, { status: 409, statusText: 'Conflict' });

    const retry = http.expectOne('/api/v1/tenants');
    const body = retry.request.body as { slug: string; name: string };
    expect(body.slug).toMatch(/^my-cold-room-[0-9a-f]{4}$/);
    expect(body.name).toBe('My Cold Room');
    retry.flush({ tenant: { tenantId: 't1' }, adminUser: { userId: 'u1' } });

    http.expectOne('/api/v1/auth/login').flush(SESSION);
  });

  it('S1.7 the URL language wins: ?lang=ar renders RTL and posts adminLocale "ar"', async () => {
    configure('ar');
    http = TestBed.inject(HttpTestingController);
    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();

    expect(document.documentElement.getAttribute('dir')).toBe('rtl');
    expect(document.documentElement.getAttribute('lang')).toBe('ar');

    fill(fixture.componentInstance);
    fixture.componentInstance.submit();

    const request = http.expectOne('/api/v1/tenants');
    expect((request.request.body as { adminLocale: string }).adminLocale).toBe('ar');
    request.flush({ tenant: { tenantId: 't1' }, adminUser: { userId: 'u1' } });
    http.expectOne('/api/v1/auth/login').flush(SESSION);
  });

  it('S1.7b no ?lang means English on the wire', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);
    vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();

    expect(document.documentElement.getAttribute('dir')).toBe('ltr');

    fill(fixture.componentInstance);
    fixture.componentInstance.submit();

    const request = http.expectOne('/api/v1/tenants');
    expect((request.request.body as { adminLocale: string }).adminLocale).toBe('en');
    request.flush({ tenant: { tenantId: 't1' }, adminUser: { userId: 'u1' } });
    http.expectOne('/api/v1/auth/login').flush(SESSION);
  });

  it('S1.8 the route is public and renders no shell', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);

    const route = routes.find((candidate) => candidate.path === 'signup');
    expect(route).toBeTruthy();
    expect(route?.canActivate).toBeUndefined();
    expect(route?.children).toBeUndefined();

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('app-shell, nav.shell, .shell')).toBeNull();
    expect(element.querySelector('form')).not.toBeNull();
  });

  it('S2b links to the guide, so a visitor can read before creating a workspace', async () => {
    configure();
    http = TestBed.inject(HttpTestingController);

    const fixture = TestBed.createComponent(SignupPage);
    await fixture.whenStable();
    fixture.detectChanges();

    const link = (fixture.nativeElement as HTMLElement).querySelector('a[href="/how-it-works"]');
    expect(link).not.toBeNull();
    expect(link?.textContent).toContain('How it works');
  });
});
