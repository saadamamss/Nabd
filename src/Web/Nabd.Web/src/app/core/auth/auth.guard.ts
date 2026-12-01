import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from './auth.service';

/**
 * The customer shell: authenticated AND tenant-bearing (spec 09b S7a).
 * Unauthenticated → /login?returnUrl=… (spec 01, test 7); a staff session has
 * no tenant, so every customer page would be a dead request — it goes to the
 * console instead. That console is a child of this same shell, so its pages
 * pass here and `platformGuard` decides them.
 */
export const authGuard: CanActivateFn = (_route, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);

  if (!auth.isAuthenticated()) {
    return router.createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
  }

  const user = auth.user();
  if (user === null) {
    return router.createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
  }
  if (user.tenantId !== null) return true;

  // Both realms share this shell, and the staff pages live under it. Let the
  // staff session into its own subtree (platformGuard still decides each page)
  // — redirecting here as well would send /platform to /platform forever.
  return state.url.startsWith('/platform') ? true : router.createUrlTree(['/platform']);
};
