import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from './auth.service';

/**
 * The customer shell: authenticated AND tenant-bearing (spec 09b S7a).
 * Unauthenticated → /login?returnUrl=… (spec 01, test 7); a staff session has
 * no tenant, so every customer page would be a dead request — it goes to the
 * console instead.
 */
export const authGuard: CanActivateFn = (_route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);

  if (!auth.isAuthenticated()) {
    return router.createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
  }

  const user = auth.user();
  return user !== null && user.tenantId !== null ? true : router.createUrlTree(['/platform']);
};
