import { computed, inject, Injectable, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { catchError, finalize, map, Observable, of, shareReplay, tap, throwError } from 'rxjs';
import { API_BASE } from '../api/api.config';
import { AppLocale, LoginResponse, UserSnapshot } from './auth.models';

/** Every auth door is called with credentials so the cookie rides along. */
const CREDENTIALS = { withCredentials: true } as const;

/**
 * A failed `/logout` cannot delete an HttpOnly cookie from script. This local
 * flag (a boolean, never a token) keeps the next reload from resurrecting the
 * session, and makes boot finish the kill instead.
 */
const SIGNED_OUT_KEY = 'nabd.signed-out';

/**
 * The realm, persisted beside the signed-out flag — a marker, never a credential.
 * The refresh door is realm-specific (two cookie names), and after a reload the
 * app cannot know its realm until that door answers, so the realm must survive
 * in storage. `tenant` is stored as the ABSENCE of the key: a missing marker is
 * the pre-existing behaviour, and a tenant session writes nothing.
 */
const REALM_KEY = 'nabd.realm';
type Realm = 'tenant' | 'platform';

function signedOut(): boolean {
  try {
    return sessionStorage.getItem(SIGNED_OUT_KEY) === '1';
  } catch {
    return false;
  }
}

function readRealm(): Realm {
  try {
    return sessionStorage.getItem(REALM_KEY) === 'platform' ? 'platform' : 'tenant';
  } catch {
    return 'tenant'; // blocked storage: the pre-existing realm is the safe default
  }
}

function writeRealm(realm: Realm): void {
  try {
    if (realm === 'platform') sessionStorage.setItem(REALM_KEY, 'platform');
    else sessionStorage.removeItem(REALM_KEY);
  } catch {
    // Blocked storage: a reload falls back to the tenant door, which is a 401.
  }
}

function clearRealm(): void {
  try {
    sessionStorage.removeItem(REALM_KEY);
  } catch {
    // nothing to remove from a blocked store
  }
}

/**
 * Owns the session (spec 01, S7): the access token lives in memory only. The
 * rotating refresh token never enters JavaScript — the API sets it as an
 * HttpOnly cookie, so a reload can only restore the session by asking
 * `/auth/refresh` and letting the browser present it.
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly base = inject(API_BASE);

  private readonly session = signal<LoginResponse | null>(null);
  private refreshInFlight$: Observable<void> | null = null;

  readonly user = computed<UserSnapshot | null>(() => this.session()?.user ?? null);
  readonly accessToken = computed(() => this.session()?.accessToken ?? null);
  readonly isAuthenticated = computed(() => this.accessToken() !== null);

  login(email: string, password: string): Observable<LoginResponse> {
    return this.http
      .post<LoginResponse>(
        `${this.base}/api/v1/auth/login`,
        { email, password },
        CREDENTIALS,
      )
      .pipe(tap((response) => this.apply(response)));
  }

  /**
   * The staff door (spec 09b): one hard-coded realm, its own refresh cookie.
   * Same body and the same `apply` — the server, not the client, decides whether
   * the address belongs to the staff realm; a miss is the generic denial.
   */
  platformLogin(email: string, password: string): Observable<LoginResponse> {
    return this.http
      .post<LoginResponse>(
        `${this.base}/api/v1/platform/auth/login`,
        { email, password },
        CREDENTIALS,
      )
      .pipe(tap((response) => this.apply(response)));
  }

  /**
   * The anonymous reset-request door (spec 07): it answers 204 for every address,
   * known or not, so the caller may not infer anything from success — only a
   * 429 (with its wait) or a transport failure is a different outcome.
   */
  requestReset(email: string): Observable<void> {
    return this.http.post<void>(`${this.base}/api/v1/auth/reset-password`, { email });
  }

  /**
   * The anonymous reset-confirm door: the token travels in the body, once.
   * Success revokes every refresh token server-side, so the caller must clear
   * any local session it still holds (the cookie is already dead).
   */
  confirmReset(token: string, newPassword: string): Observable<void> {
    return this.http.post<void>(`${this.base}/api/v1/auth/reset-confirm`, {
      token,
      newPassword,
    });
  }

  /**
   * The password-change door (spec 07 C11; spec 09b S2c): self only, and the
   * caller's id comes from the token itself — the URL carries no tenant and no
   * user. No snapshot means no honest door to call, so nothing leaves the client.
   */
  changePassword(currentPassword: string, newPassword: string): Observable<void> {
    if (!this.user()) return throwError(() => new Error('changePassword needs a session snapshot'));

    return this.http.patch<void>(`${this.base}/api/v1/auth/password`, {
      currentPassword,
      newPassword,
    });
  }

  /**
   * The self language door (spec 09b S2c): same shape as the password door —
   * the token names the caller, so the URL carries no tenant or user id.
   */
  changeLocale(locale: AppLocale): Observable<void> {
    return this.http.patch<void>(`${this.base}/api/v1/auth/locale`, { locale });
  }

  /** Stores a successful login/refresh pair; the cookie rotates server-side. */
  apply(response: LoginResponse): void {
    this.session.set(response);
    writeRealm(response.user.tenantId === null ? 'platform' : 'tenant');
  }

  /** The server's locale is the truth; keep the local snapshot in step. */
  updateLocale(locale: AppLocale): void {
    this.session.update((current) =>
      current ? { ...current, user: { ...current.user, locale } } : current,
    );
  }

  /**
   * One shared refresh for every caller: a burst of 401s must not mint a burst
   * of rotations (replay of an old token revokes every session).
   */
  refresh(): Observable<void> {
    if (this.refreshInFlight$) return this.refreshInFlight$;

    this.refreshInFlight$ = this.http
      .post<LoginResponse>(this.door('/refresh'), null, CREDENTIALS)
      .pipe(
        tap((response) => this.apply(response)),
        map(() => undefined as void),
        catchError((error: unknown) => {
          this.clearLocal();
          return throwError(() => error);
        }),
        finalize(() => {
          this.refreshInFlight$ = null;
        }),
        shareReplay({ bufferSize: 1, refCount: true }),
      );

    return this.refreshInFlight$;
  }

  /**
   * App initializer: the cookie is unreadable, so the only honest way to know
   * whether a session survived the reload is to ask. A 401 means signed out.
   */
  async restore(): Promise<void> {
    // The user signed out but the server never confirmed: clear the cookie now
    // and stay signed out, rather than restoring a session they ended.
    if (signedOut()) {
      await new Promise<void>((resolve) => {
        this.logout().subscribe({ complete: () => resolve(), error: () => resolve() });
      });
      return;
    }

    await new Promise<void>((resolve) => {
      this.refresh().subscribe({ next: () => resolve(), error: () => resolve() });
    });
  }

  /**
   * Clears local state first and tells the server to revoke the cookie's
   * session; a failing or unreachable `/logout` must never trap the user.
   */
  logout(): Observable<void> {
    // The door is chosen BEFORE anything is cleared, and the realm marker is kept
    // until the server confirms: a failed logout leaves `nabd.signed-out` set so
    // boot finishes the kill, and that retry must knock on the SAME realm's door
    // or the cookie survives. The marker is not a credential — the session is
    // already gone from memory here.
    const door = this.door('/logout');
    this.session.set(null);
    this.setSignedOut(true);

    return this.http
      .post<void>(door, null, CREDENTIALS)
      .pipe(
        tap(() => {
          this.setSignedOut(false);
          clearRealm();
        }),
        catchError(() => of(void 0)),
      );
  }

  private setSignedOut(value: boolean): void {
    try {
      if (value) sessionStorage.setItem(SIGNED_OUT_KEY, '1');
      else sessionStorage.removeItem(SIGNED_OUT_KEY);
    } catch {
      // Blocked storage: logout still clears everything this tab can clear.
    }
  }

  /** The realm's auth door — the refresh and logout cookies are realm-specific. */
  private door(path: '/refresh' | '/logout'): string {
    const realm = readRealm();
    const base = realm === 'platform' ? '/api/v1/platform/auth' : '/api/v1/auth';
    return `${this.base}${base}${path}`;
  }

  clearLocal(): void {
    this.session.set(null);
    clearRealm();
  }
}
