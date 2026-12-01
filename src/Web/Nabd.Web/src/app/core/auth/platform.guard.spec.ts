import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, UrlTree } from '@angular/router';
import { AuthService } from './auth.service';
import { platformGuard } from './platform.guard';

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

const CUSTOMER_SESSION = {
  user: {
    userId: 'u1',
    tenantId: 't1',
    email: 'admin@nabd.test',
    role: 'tenant_admin',
    locale: 'en',
  },
  accessToken: 'access-1',
};

/** A tenant admin with the staff role must still fail: the realm is the pair. */
const MIXED_SESSION = {
  user: {
    userId: 'u3',
    tenantId: 't1',
    email: 'mixed@nabd.test',
    role: 'platform_admin',
    locale: 'en',
  },
  accessToken: 'access-3',
};

function run(url = '/platform/users'): true | UrlTree {
  return TestBed.runInInjectionContext(() =>
    platformGuard({} as never, { url } as never),
  ) as true | UrlTree;
}

describe('platformGuard', () => {
  let auth: AuthService;
  let router: Router;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    auth = TestBed.inject(AuthService);
    router = TestBed.inject(Router);
    sessionStorage.clear();
  });

  it('T7.3 a tenant-less platform_admin passes through', () => {
    auth.apply(STAFF_SESSION);

    expect(run()).toBe(true);
  });

  it('T7.3 a customer is sent to /overview', () => {
    auth.apply(CUSTOMER_SESSION);

    const result = run();
    expect(result instanceof UrlTree).toBe(true);
    expect(router.serializeUrl(result as UrlTree)).toBe('/overview');
  });

  it('T7.3 an anonymous visitor goes to the one sign-in door with the page it asked for', () => {
    const result = run();
    expect(result instanceof UrlTree).toBe(true);
    expect(router.serializeUrl(result as UrlTree)).toBe('/login?returnUrl=%2Fplatform%2Fusers');
  });

  it('T7.3 the role without the realm still fails', () => {
    auth.apply(MIXED_SESSION);

    const result = run();
    expect(result instanceof UrlTree).toBe(true);
    expect(router.serializeUrl(result as UrlTree)).toBe('/overview');
  });
});
