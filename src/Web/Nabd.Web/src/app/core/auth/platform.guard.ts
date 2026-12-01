import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { PLATFORM_ADMIN } from './auth.models';
import { AuthService } from './auth.service';

/**
 * The staff area is for a tenant-less `platform_admin` only (spec 09).
 * A customer is sent home; an anonymous visitor needs the staff door — which is
 * a different form and a different realm, so it cannot be `/login`.
 */
export const platformGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const user = auth.user();

  if (user !== null && user.role === PLATFORM_ADMIN && user.tenantId === null) return true;

  return router.createUrlTree([auth.isAuthenticated() ? '/overview' : '/platform/login']);
};
