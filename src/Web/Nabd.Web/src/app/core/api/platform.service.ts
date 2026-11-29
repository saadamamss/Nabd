import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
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

  /** Spec 06 S3's read door: newest first, `limit` 1–200, `total` the true count. */
  feedback(limit = 50): Observable<PlatformFeedbackList> {
    return this.http.get<PlatformFeedbackList>(this.url('/api/v1/platform/feedback'), {
      params: { limit: String(limit) },
    });
  }
}
