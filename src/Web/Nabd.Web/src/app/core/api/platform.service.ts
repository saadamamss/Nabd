import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { UserSnapshot } from '../auth/auth.models';
import { API_BASE } from './api.config';

/**
 * FR-60/61 as the audited lane returns it (P5 spec 09 S1): identity + status +
 * usage. The counts are the server's definitions, never the page's:
 * `activeAssets` = assets whose `is_active` is true; `activeDevices` = the
 * credential pair (`token_revoked_at IS NULL AND is_active`) — credentials the
 * workspace holds, not devices currently publishing; `readings24h` = readings
 * summed over the last 24 h, because "messages/day" is not a stored fact.
 */
export interface FleetTenant {
  tenantId: string;
  name: string;
  locale: string;
  isActive: boolean;
  createdAtUtc: string;
  activeAssets: number;
  activeDevices: number;
  readings24h: number;
}

/** One stored feedback message (spec 06 S3's door): the STAMPED author, no join. */
export interface PlatformFeedbackRow {
  id: string;
  tenantName: string;
  authorEmail: string;
  authorDisplayName?: string | null;
  page: string;
  locale: string;
  message: string;
  contactEmail?: string | null;
  createdAt: string;
}

/** A page of feedback plus the table's TRUE total — a page size is not a count. */
export interface PlatformFeedbackList {
  items: PlatformFeedbackRow[];
  total: number;
}

/**
 * One row of the fleet-wide user list (spec 09b S4a). `tenantId` is null only in
 * the staff realm, which these doors cannot reach.
 */
export interface PlatformUserRow {
  userId: string;
  tenantId: string | null;
  tenantName: string | null;
  email: string;
  displayName: string;
  locale: string;
  role: string;
  createdAt: string;
}

/** A page of users plus the TRUE total — the page length is never the count. */
export interface PlatformUserList {
  items: PlatformUserRow[];
  total: number;
}

/** The create body on the platform lane: the workspace travels in the URL. */
export interface PlatformNewUser {
  email: string;
  displayName: string;
  roleCode: string;
  password: string;
  locale: string;
}

/**
 * One staff account (spec 09b S5's admins door). `activated` is false while
 * `password_hash IS NULL` — an invited account whose link was never used, so the
 * page can offer to resend it (S7c).
 */
export interface PlatformAdminRow {
  userId: string;
  email: string;
  displayName: string;
  locale: string;
  createdAt: string;
  activated: boolean;
}

/** An invitation: never a password, because one never travels to a second person. */
export interface PlatformNewAdmin {
  email: string;
  displayName: string;
  locale: string;
}

/**
 * The platform console's only client (spec 09 S2). Both writes answer 204 and
 * the page refetches the fleet afterwards — the server's list stays the truth.
 */
@Injectable({ providedIn: 'root' })
export class PlatformApi {
  private readonly http = inject(HttpClient);
  private readonly base = inject(API_BASE);

  private url(path: string): string {
    return `${this.base}${path}`;
  }

  fleet(): Observable<FleetTenant[]> {
    return this.http.get<FleetTenant[]>(this.url('/api/v1/platform/tenants'));
  }

  disable(tenantId: string): Observable<void> {
    return this.http.post<void>(this.url(`/api/v1/platform/tenants/${tenantId}/disable`), null);
  }

  enable(tenantId: string): Observable<void> {
    return this.http.post<void>(this.url(`/api/v1/platform/tenants/${tenantId}/enable`), null);
  }

  /** S4a/S4b: the fleet-wide customer accounts, `limit`/`offset` clamped in the door. */
  users(limit = 200, offset = 0): Observable<PlatformUserList> {
    return this.http.get<PlatformUserList>(this.url('/api/v1/platform/users'), {
      params: { limit: String(limit), offset: String(offset) },
    });
  }

  createUser(tenantId: string, body: PlatformNewUser): Observable<UserSnapshot> {
    return this.http.post<UserSnapshot>(this.url(`/api/v1/platform/users/${tenantId}`), body);
  }

  setUserRole(tenantId: string, userId: string, role: string): Observable<UserSnapshot> {
    return this.http.patch<UserSnapshot>(
      this.url(`/api/v1/platform/users/${tenantId}/${userId}/role`),
      { role },
    );
  }

  setUserLocale(tenantId: string, userId: string, locale: string): Observable<UserSnapshot> {
    return this.http.patch<UserSnapshot>(
      this.url(`/api/v1/platform/users/${tenantId}/${userId}/locale`),
      { locale },
    );
  }

  deleteUser(tenantId: string, userId: string): Observable<void> {
    return this.http.delete<void>(this.url(`/api/v1/platform/users/${tenantId}/${userId}`));
  }

  /** S5's staff list: tenant-less rows only, ordered by creation. */
  admins(): Observable<PlatformAdminRow[]> {
    return this.http.get<PlatformAdminRow[]>(this.url('/api/v1/platform/admins'));
  }

  inviteAdmin(body: PlatformNewAdmin): Observable<PlatformAdminRow> {
    return this.http.post<PlatformAdminRow>(this.url('/api/v1/platform/admins'), body);
  }

  /** Name and locale only — the door refuses to carry email or a password. */
  updateAdmin(userId: string, body: { displayName: string; locale: string }): Observable<PlatformAdminRow> {
    return this.http.patch<PlatformAdminRow>(this.url(`/api/v1/platform/admins/${userId}`), body);
  }

  deleteAdmin(userId: string): Observable<void> {
    return this.http.delete<void>(this.url(`/api/v1/platform/admins/${userId}`));
  }

  /** Spec 06 S3's read door: newest first, `limit` 1–200, `total` the true count. */
  feedback(limit = 50): Observable<PlatformFeedbackList> {
    return this.http.get<PlatformFeedbackList>(this.url('/api/v1/platform/feedback'), {
      params: { limit: String(limit) },
    });
  }
}
