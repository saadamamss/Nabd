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
}
