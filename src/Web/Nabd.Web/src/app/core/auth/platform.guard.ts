import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { PLATFORM_ADMIN } from './auth.models';
import { AuthService } from './auth.service';

/**
 * The staff area is for a tenant-less `platform_admin` only (spec 09).
 * A customer is sent home; an anonymous visitor goes to the ONE sign-in door —
 * the same form a customer uses, because the server, not the URL, decides the
 * realm from the address (spec 09b).
 */
export const platformGuard: CanActivateFn = (_route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const user = auth.user();

  if (user !== null && user.role === PLATFORM_ADMIN && user.tenantId === null) return true;

  return auth.isAuthenticated()
    ? router.createUrlTree(['/overview'])
    : router.createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};
