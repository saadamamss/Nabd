import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, provideRouter, Router, RouterStateSnapshot, UrlTree } from '@angular/router';
import { authGuard } from './auth.guard';
import { AuthService } from './auth.service';

const SESSION = {
  user: {
    userId: 'u1',
    tenantId: 't1',
    email: 'admin@nabd.test',
    role: 'admin',
    locale: 'en',
  },
  accessToken: 'access-1',
  refreshToken: 'refresh-1',
};

const STAFF_SESSION = {
  user: {
    userId: 'u2',
    tenantId: null,
    email: 'owner@nabd.test',
    role: 'platform_admin',
    locale: 'en',
  },
  accessToken: 'access-2',
};

describe('authGuard', () => {
  let auth: AuthService;
  let router: Router;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    auth = TestBed.inject(AuthService);
    router = TestBed.inject(Router);
    sessionStorage.clear();
  });

  it('unauthenticated /assets → /login?returnUrl=/assets', () => {
    const result = TestBed.runInInjectionContext(() =>
      authGuard({} as ActivatedRouteSnapshot, { url: '/assets' } as RouterStateSnapshot),
    );

    expect(result instanceof UrlTree).toBe(true);
    expect(router.serializeUrl(result as UrlTree)).toBe('/login?returnUrl=%2Fassets');
  });

  it('an authenticated session passes through', () => {
    auth.apply(SESSION);

    const result = TestBed.runInInjectionContext(() =>
      authGuard({} as ActivatedRouteSnapshot, { url: '/assets' } as RouterStateSnapshot),
    );

    expect(result).toBe(true);
  });

  it('T7.2 a staff session is sent to the console, never into a tenant shell', () => {
    auth.apply(STAFF_SESSION);

    const result = TestBed.runInInjectionContext(() =>
      authGuard({} as ActivatedRouteSnapshot, { url: '/overview' } as RouterStateSnapshot),
    );

    expect(result instanceof UrlTree).toBe(true);
    expect(router.serializeUrl(result as UrlTree)).toBe('/platform');
  });

  it('a staff session may enter its own console (the shell is shared)', () => {
    auth.apply(STAFF_SESSION);

    // The staff routes are children of this shell; bouncing them here too
    // would redirect /platform to /platform without end.
    const result = TestBed.runInInjectionContext(() =>
      authGuard({} as ActivatedRouteSnapshot, { url: '/platform/users' } as RouterStateSnapshot),
    );

    expect(result).toBe(true);
  });
});
