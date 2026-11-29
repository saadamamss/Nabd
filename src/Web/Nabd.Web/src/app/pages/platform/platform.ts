import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ApiProblem, describeApiError } from '../../core/api/api-error';
import { FleetTenant, PlatformApi } from '../../core/api/platform.service';
import { NoticeService } from '../../core/ui/notice.service';

interface FleetTotals {
  tenants: number;
  disabled: number;
  assets: number;
  devices: number;
  readings: number;
}

/**
 * FR-60/61 (P5 spec 09 S2): the fleet, with the usage the audited lane can
 * prove, and the one write that lane owns — enable/disable.
 *
 * The page never invents a number: every count is the server's, and after a
 * write it refetches instead of flipping the row optimistically (K9). The
 * disable copy states what the gate does NOT stop — ingestion, rules, alerting
 * keep running (K5) — because a softer sentence would hide a 15-minute hole and
 * a shriller one would be false.
 */
@Component({
  selector: 'app-platform-page',
  imports: [RouterLink, TranslocoPipe],
  template: `
    <section class="ui-page">
      <header class="ui-head">
        <div>
          <span class="ui-kicker">{{ 'nav.platform' | transloco }}</span>
          <h1 class="ui-title">{{ 'platform.title' | transloco }}</h1>
          <p class="ui-sub">{{ 'platform.body' | transloco }}</p>
        </div>
        <div class="ui-actions">
          <a class="ui-btn" routerLink="/platform/feedback">{{ 'platform.feedback.open' | transloco }}</a>
          <button class="ui-btn" type="button" (click)="load()" [disabled]="loading()">
            {{ (loading() ? 'common.loading' : 'platform.refresh') | transloco }}
          </button>
        </div>
      </header>

      @if (rows().length) {
        <dl class="fleet" [attr.aria-label]="'platform.totals' | transloco">
          <div class="fleet-item">
            <dt>{{ 'platform.tenants' | transloco }}</dt>
            <dd dir="ltr">{{ formatNumber(totals().tenants) }}</dd>
          </div>
          <div class="fleet-item">
            <dt>{{ 'platform.disabledCount' | transloco }}</dt>
            <dd dir="ltr">{{ formatNumber(totals().disabled) }}</dd>
          </div>
          <div class="fleet-item">
            <dt>{{ 'platform.activeAssets' | transloco }}</dt>
            <dd dir="ltr">{{ formatNumber(totals().assets) }}</dd>
          </div>
          <div class="fleet-item">
            <dt>{{ 'platform.activeDevices' | transloco }}</dt>
            <dd dir="ltr">{{ formatNumber(totals().devices) }}</dd>
          </div>
          <div class="fleet-item">
            <dt>{{ 'platform.readings24h' | transloco }}</dt>
            <dd dir="ltr">{{ formatNumber(totals().readings) }}</dd>
          </div>
        </dl>
      }

      <!-- one error surface: inside the open dialog when it exists (behind the
           overlay nobody would read it), otherwise above the table -->
      @if (!confirmTarget() && error(); as problem) {
        <p class="ui-note is-error">
          {{ problem.key | transloco }}
          @if (problem.code) {
            <code>{{ problem.code }}</code>
          }
          <button class="ui-btn is-small" type="button" (click)="load()">
            {{ 'common.retry' | transloco }}
          </button>
        </p>
      }

      @if (confirmTarget(); as target) {
        <div class="ui-overlay" role="presentation" (keydown.escape)="closeConfirm()">
          <div class="ui-dialog" role="dialog" aria-modal="true" aria-labelledby="tenant-toggle">
            <h2 id="tenant-toggle">
              {{
                (target.isActive ? 'platform.disableTitle' : 'platform.enableTitle')
                  | transloco: { name: target.name }
              }}
            </h2>
            <p class="ui-note">
              {{ (target.isActive ? 'platform.disableBody' : 'platform.enableBody') | transloco }}
            </p>
            @if (error(); as problem) {
              <p class="ui-note is-error">
                {{ problem.key | transloco }}
                @if (problem.code) {
                  <code>{{ problem.code }}</code>
                }
              </p>
            }
            <div class="ui-actions">
              <button type="button" class="ui-btn" (click)="closeConfirm()" [disabled]="busy()">
                {{ 'common.cancel' | transloco }}
              </button>
              <button
                type="button"
                class="ui-btn"
                [class.is-danger]="target.isActive"
                [class.is-primary]="!target.isActive"
                (click)="toggle(target)"
                [disabled]="busy()"
              >
                {{
                  (busy()
                    ? 'common.saving'
                    : target.isActive
                      ? 'platform.disable'
                      : 'platform.enable'
                  ) | transloco
                }}
              </button>
            </div>
          </div>
        </div>
      }

      @if (loading()) {
        <p class="ui-note">{{ 'common.loading' | transloco }}</p>
      } @else if (!rows().length) {
        <p class="ui-panel ui-empty">{{ 'platform.empty' | transloco }}</p>
      } @else {
        <div class="ui-table-wrap">
          <table class="ui-table">
            <thead>
              <tr>
                <th scope="col">{{ 'common.name' | transloco }}</th>
                <th scope="col">{{ 'platform.locale' | transloco }}</th>
                <th scope="col">{{ 'platform.created' | transloco }}</th>
                <th scope="col">{{ 'platform.status' | transloco }}</th>
                <th scope="col" class="is-numeric">{{ 'platform.activeAssets' | transloco }}</th>
                <th scope="col" class="is-numeric">{{ 'platform.activeDevices' | transloco }}</th>
                <th scope="col" class="is-numeric">{{ 'platform.readings24h' | transloco }}</th>
                <th scope="col">{{ 'common.actions' | transloco }}</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.tenantId) {
                <tr [class.is-off]="!row.isActive">
                  <td>
                    <strong>{{ row.name }}</strong>
                  </td>
                  <td>{{ ('locale.' + row.locale) | transloco }}</td>
                  <td dir="ltr">{{ formatDate(row.createdAtUtc) }}</td>
                  <td>
                    <span class="status" [class.is-off]="!row.isActive">
                      @if (row.isActive) {
                        <svg
                          viewBox="0 0 24 24"
                          fill="none"
                          stroke="currentColor"
                          stroke-width="2"
                          stroke-linecap="round"
                          stroke-linejoin="round"
                          aria-hidden="true"
                        >
                          <circle cx="12" cy="12" r="9" />
                          <path d="m8.5 12.5 2.5 2.5 4.5-5" />
                        </svg>
                      } @else {
                        <svg
                          viewBox="0 0 24 24"
                          fill="none"
                          stroke="currentColor"
                          stroke-width="2"
                          stroke-linecap="round"
                          stroke-linejoin="round"
                          aria-hidden="true"
                        >
                          <circle cx="12" cy="12" r="9" />
                          <path d="M8 12h8" />
                        </svg>
                      }
                      {{ (row.isActive ? 'platform.isActive' : 'platform.isDisabled') | transloco }}
                    </span>
                  </td>
                  <td class="is-numeric" dir="ltr">{{ formatNumber(row.activeAssets) }}</td>
                  <td class="is-numeric" dir="ltr">{{ formatNumber(row.activeDevices) }}</td>
                  <td class="is-numeric" dir="ltr">{{ formatNumber(row.readings24h) }}</td>
                  <td>
                    <button
                      type="button"
                      class="ui-btn is-small"
                      [class.is-danger]="row.isActive"
                      (click)="askToggle(row)"
                      [disabled]="busy() || pendingId() === row.tenantId"
                    >
                      {{ (row.isActive ? 'platform.disable' : 'platform.enable') | transloco }}
                    </button>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <p class="ui-hint">{{ 'platform.usageHint' | transloco }}</p>
      }
    </section>
  `,
  styles: `
    .fleet {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(9rem, 1fr));
      gap: 0.75rem;
      margin: 0 0 1.5rem;
    }

    .fleet-item {
      padding: 0.9rem 1rem;
      border: 1px solid var(--app-border);
      border-radius: var(--app-radius-md);
      background: linear-gradient(160deg, var(--app-surface), var(--app-surface-muted));
    }

    .fleet-item dt {
      color: var(--app-text-muted);
      font-size: 0.75rem;
      font-weight: 600;
    }

    .fleet-item dd {
      margin: 0.3rem 0 0;
      font-size: 1.35rem;
      font-weight: 650;
      font-variant-numeric: tabular-nums;
      letter-spacing: -0.01em;
    }

    .is-numeric {
      text-align: end;
      font-variant-numeric: tabular-nums;
    }

    .status {
      display: inline-flex;
      align-items: center;
      gap: 0.4rem;
      padding-block: 0.2rem;
      padding-inline: 0.6rem 0.7rem;
      border-radius: 999px;
      background: color-mix(in srgb, var(--app-healthy) 14%, transparent);
      color: var(--app-healthy);
      font-size: 0.75rem;
      font-weight: 600;
      white-space: nowrap;
    }

    .status.is-off {
      background: color-mix(in srgb, var(--app-offline) 16%, transparent);
      color: var(--app-offline);
    }

    .status svg {
      inline-size: 0.95rem;
      block-size: 0.95rem;
    }

    tr.is-off td {
      color: var(--app-text-muted);
    }

    @media (width <= 48rem) {
      .fleet {
        grid-template-columns: repeat(2, minmax(0, 1fr));
      }
    }
  `,
})
export class PlatformPage implements OnInit {
  private readonly api = inject(PlatformApi);
  private readonly notice = inject(NoticeService);
  private readonly i18n = inject(TranslocoService);

  readonly rows = signal<FleetTenant[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiProblem | null>(null);
  readonly busy = signal(false);
  /** The one row whose write is in flight — never the whole table. */
  readonly pendingId = signal<string | null>(null);
  readonly confirmTarget = signal<FleetTenant | null>(null);

  readonly totals = computed<FleetTotals>(() =>
    this.rows().reduce<FleetTotals>(
      (sum, row) => ({
        tenants: sum.tenants + 1,
        disabled: sum.disabled + (row.isActive ? 0 : 1),
        assets: sum.assets + row.activeAssets,
        devices: sum.devices + row.activeDevices,
        readings: sum.readings + row.readings24h,
      }),
      { tenants: 0, disabled: 0, assets: 0, devices: 0, readings: 0 },
    ),
  );

  ngOnInit(): void {
    this.load();
  }

  /**
   * `quiet` refreshes in place: a write must not blink the table it confirmed.
   * `clearError=false` keeps a refusal on screen across the refetch it caused
   * (a 404 must not be wiped by the list it asked for).
   */
  load(quiet = false, clearError = true): void {
    if (!quiet) this.loading.set(true);
    this.api.fleet().subscribe({
      next: (rows) => {
        this.rows.set(rows);
        if (clearError) this.error.set(null);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(describeApiError(error));
        if (!quiet) this.rows.set([]);
        this.loading.set(false);
      },
    });
  }

  askToggle(row: FleetTenant): void {
    this.error.set(null);
    this.confirmTarget.set(row);
  }

  closeConfirm(): void {
    if (this.busy()) return;
    this.confirmTarget.set(null);
    this.error.set(null);
  }

  /**
   * No optimistic flip (K9): the row changes when the refetch says so. A 404
   * means the dialog names a tenant the server no longer has, so it closes and
   * the fleet is refetched; any other refusal stays visible inside the dialog.
   */
  toggle(row: FleetTenant): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    this.pendingId.set(row.tenantId);

    const call = row.isActive ? this.api.disable(row.tenantId) : this.api.enable(row.tenantId);

    call.subscribe({
      next: () => {
        this.busy.set(false);
        this.pendingId.set(null);
        this.confirmTarget.set(null);
        this.notice.show(row.isActive ? 'toast.tenantDisabled' : 'toast.tenantEnabled', 'success');
        this.load(true);
      },
      error: (error: unknown) => {
        const problem = describeApiError(error);
        this.busy.set(false);
        this.pendingId.set(null);
        this.error.set(problem);
        this.notice.show(problem.key, 'error');

        if (
          problem.code === 'identity:tenant_not_found' ||
          problem.code === 'identity:cross_tenant_target'
        ) {
          this.confirmTarget.set(null);
          this.load(true, false);
        }
      },
    });
  }

  /** Grouping is ASCII on purpose: digits stay numeric-LTR in both layouts. */
  formatNumber(value: number): string {
    return new Intl.NumberFormat('en-US').format(value);
  }

  formatDate(iso: string): string {
    const date = new Date(iso);
    if (Number.isNaN(date.getTime())) return '';
    return new Intl.DateTimeFormat(this.i18n.getActiveLang(), { dateStyle: 'medium' }).format(date);
  }
}
