import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { provideTestTransloco } from '../../testing/test-transloco';
import { AuthService } from '../../core/auth/auth.service';
import { LocaleService } from '../../core/i18n/locale.service';
import { NoticeService } from '../../core/ui/notice.service';
import { PlatformSettingsPage } from './platform-settings';

const PASSWORD = '/api/v1/auth/password';
const LOCALE = '/api/v1/auth/locale';

const SESSION = {
  user: {
    userId: 'a1',
    tenantId: null,
    email: 'owner@nabd.test',
    role: 'platform_admin',
    locale: 'en',
  },
  accessToken: 'access-1',
};

interface Rig {
  fixture: ComponentFixture<PlatformSettingsPage>;
  http: HttpTestingController;
  page: PlatformSettingsPage;
  host: HTMLElement;
}

function setup(): Rig {
  TestBed.configureTestingModule({
    imports: [PlatformSettingsPage],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      ...provideTestTransloco(),
    ],
  });

  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(AuthService).apply(SESSION);

  const fixture = TestBed.createComponent(PlatformSettingsPage);
  fixture.detectChanges();

  return {
    fixture,
    http,
    page: fixture.componentInstance,
    host: fixture.nativeElement as HTMLElement,
  };
}

describe('PlatformSettingsPage', () => {
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
  });

  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  it('changes the password through the realm-blind door, then signs out honestly', () => {
    const rig = setup();
    const auth = TestBed.inject(AuthService);
    const notice = TestBed.inject(NoticeService);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    rig.page.form.setValue({ current: 'owner-dev-pass-2', password: 'GoodPass12' });
    rig.page.submit();
    rig.fixture.detectChanges();

    const call = rig.http.expectOne(PASSWORD);
    expect(call.request.method).toBe('PATCH');
    expect(call.request.body).toEqual({
      currentPassword: 'owner-dev-pass-2',
      newPassword: 'GoodPass12',
    });
    call.flush(null, { status: 204, statusText: 'No Content' });
    rig.fixture.detectChanges();

    // every refresh token is dead server-side: keeping the session would lie
    expect(auth.user()).toBeNull();
    expect(navigate).toHaveBeenCalledWith(['/login']);
    expect(notice.notices().map((item) => item.key)).toContain('platform.settings.saved');
    rig.http.expectNone('/api/v1/auth/logout');
  });

  it('names a wrong current password at the form and keeps the session', () => {
    const rig = setup();
    const auth = TestBed.inject(AuthService);

    rig.page.form.setValue({ current: 'wrong-one', password: 'GoodPass12' });
    rig.page.submit();
    rig.http
      .expectOne(PASSWORD)
      .flush(
        { code: 'identity:invalid_credentials' },
        { status: 401, statusText: 'Unauthorized' },
      );
    rig.fixture.detectChanges();

    expect(rig.host.textContent).toContain('That is not your current password.');
    expect(auth.isAuthenticated()).toBe(true);
    expect(rig.page.saving()).toBe(false);
  });

  it('saves the language through the self door and applies it immediately', () => {
    const rig = setup();
    const locale = TestBed.inject(LocaleService);
    const notice = TestBed.inject(NoticeService);

    rig.page.saveLocale('ar');
    rig.fixture.detectChanges();

    const call = rig.http.expectOne(LOCALE);
    expect(call.request.method).toBe('PATCH');
    expect(call.request.body).toEqual({ locale: 'ar' });
    call.flush(null, { status: 204, statusText: 'No Content' });
    rig.fixture.detectChanges();

    expect(locale.locale()).toBe('ar');
    expect(document.documentElement.getAttribute('dir')).toBe('rtl');
    expect(notice.notices().map((item) => item.key)).toContain('toast.localeChanged');
  });

  it('neither call carries a tenant or a user id in its URL', () => {
    const rig = setup();
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    rig.page.form.setValue({ current: 'owner-dev-pass-2', password: 'GoodPass12' });
    rig.page.submit();
    const password = rig.http.expectOne(PASSWORD);
    expect(password.request.url).toBe(PASSWORD);
    password.flush(null, { status: 204, statusText: 'No Content' });

    // the password door ended the session, so re-apply one for the second fact
    TestBed.inject(AuthService).apply(SESSION);
    rig.page.saveLocale('ar');
    const locale = rig.http.expectOne(LOCALE);
    expect(locale.request.url).toBe(LOCALE);
    locale.flush(null, { status: 204, statusText: 'No Content' });

    for (const url of [PASSWORD, LOCALE]) {
      expect(url).not.toContain('/tenants/');
      expect(url).not.toContain('/users/');
    }
  });
});
