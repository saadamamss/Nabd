import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { API_BASE } from './api.config';

/**
 * P7 spec 01: the anonymous registration door's wire shape, verified against
 * `RegisterTenantRequest` in the Identity contracts. The server returns the
 * created tenant + first user and **no token** — the caller signs in next.
 */
export interface RegisterTenantRequest {
  name: string;
  slug: string;
  adminEmail: string;
  adminDisplayName: string;
  adminPassword: string;
  adminLocale: string;
}

export interface TenantRegistration {
  tenant: { tenantId: string };
  adminUser: { userId: string };
}

@Injectable({ providedIn: 'root' })
export class SignupApi {
  private readonly http = inject(HttpClient);
  private readonly base = inject(API_BASE);

  register(body: RegisterTenantRequest): Observable<TenantRegistration> {
    return this.http.post<TenantRegistration>(`${this.base}/api/v1/tenants`, body);
  }
}
