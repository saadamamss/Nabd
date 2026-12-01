import { Component, computed, ElementRef, inject, OnInit, signal, viewChild } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ApiProblem, describeApiError } from '../../core/api/api-error';
import { FleetTenant, PlatformApi, PlatformUserRow } from '../../core/api/platform.service';
import { NoticeService } from '../../core/ui/notice.service';
import { SelectComponent, type SelectOption } from '../../core/ui/select';

/**
 * P5 spec 09b S7b — the platform user manager's screen, over S4's doors.
 *
 * The page is the staff realm of the People page: same five verbs, one table
 * across the fleet, and the same discipline (spec 02 A9) — the server owns every
 * law, a refusal is rendered where it lands, and the list is refetched instead
 * of hand-patched. The role select offers `viewer` and `tenant_admin` only: the
 * staff role is the admins page's product, and a disabled option is not a wall.
 */
@Component({
  selector: 'app-platform-users',
  imports: [NgTemplateOutlet, ReactiveFormsModule, RouterLink, SelectComponent, TranslocoPipe],
  template: `
    <section class="ui-page">
      <header class="ui-head">
        <div>
          <span class="ui-kicker">{{ 'nav.platform' | transloco }}</span>
          <h1 class="ui-title">{{ 'platform.users.title' | transloco }}</h1>
          <p class="ui-sub">{{ 'platform.users.body' | transloco }}</p>
        </div>
        <div class="ui-actions">
          <a class="ui-btn" routerLink="/platform">{{ 'common.back' | transloco }}</a>
          <button class="ui-btn is-primary" type="button" (click)="openCreate()">
            {{ 'platform.users.create' | transloco }}
          </button>
        </div>
      </header>

      <!-- one error surface, rendered where the user is looking: inside the open
           dialog, otherwise above the table -->
      <ng-template #problem>
        @if (error(); as problem) {
          <p class="ui-note is-error">
            {{ problem.key | transloco }}
            @if (problem.code) {
              <code>{{ problem.code }}</code>
            }
          </p>
        }
      </ng-template>

      @if (!creating() && !removeTarget()) {
        <ng-container *ngTemplateOutlet="problem" />
      }

      @if (creating()) {
        <div class="ui-overlay" role="presentation" (keydown.escape)="closeCreate()">
          <div class="ui-dialog" role="dialog" aria-modal="true" aria-labelledby="create-platform-user">
            <h2 id="create-platform-user">{{ 'platform.users.create' | transloco }}</h2>
            <ng-container *ngTemplateOutlet="problem" />
            <form [formGroup]="form" (ngSubmit)="create()">
              <div class="ui-grid">
                <div class="ui-field">
                  <span>{{ 'platform.users.tenant' | transloco }}</span>
                  <app-select
                    formControlName="tenant"
                    [options]="tenantOptions()"
                    [ariaLabel]="'platform.users.tenant' | transloco"
                    [required]="true"
                  />
                </div>
                <label class="ui-field">
                  <span>{{ 'platform.users.email' | transloco }}</span>
                  <input #createEmail type="email" formControlName="email" autocomplete="off" required />
                </label>
                <label class="ui-field">
                  <span>{{ 'platform.users.name' | transloco }}</span>
                  <input type="text" formControlName="displayName" required />
                </label>
                <div class="ui-field">
                  <span>{{ 'platform.users.role' | transloco }}</span>
                  <app-select
                    formControlName="role"
                    [options]="roleOptions"
                    [ariaLabel]="'platform.users.role' | transloco"
                  />
                </div>
                <div class="ui-field">
                  <span>{{ 'platform.users.locale' | transloco }}</span>
                  <app-select
                    formControlName="locale"
                    [options]="localeOptions"
                    [ariaLabel]="'platform.users.locale' | transloco"
                  />
                </div>
                <label class="ui-field">
                  <span>{{ 'users.password' | transloco }}</span>
                  <input type="password" formControlName="password" autocomplete="new-password" required />
                  <small>{{ 'users.passwordHint' | transloco }}</small>
                </label>
              </div>
              <div class="ui-actions">
                <button class="ui-btn" type="button" (click)="closeCreate()" [disabled]="creatingBusy()">
                  {{ 'common.cancel' | transloco }}
                </button>
                <button class="ui-btn is-primary" type="submit" [disabled]="form.invalid || creatingBusy()">
                  {{ (creatingBusy() ? 'common.saving' : 'platform.users.create') | transloco }}
                </button>
              </div>
            </form>
          </div>
        </div>
      }

      @if (removeTarget(); as target) {
        <div class="ui-overlay" role="presentation">
          <div class="ui-dialog" role="dialog" aria-modal="true" aria-labelledby="remove-platform-user">
            <h2 id="remove-platform-user">{{ 'users.deleteTitle' | transloco }}</h2>
            <p class="ui-note">{{ 'users.deleteBody' | transloco: { email: target.email } }}</p>
            <ng-container *ngTemplateOutlet="problem" />
            <div class="ui-actions">
              <button class="ui-btn" type="button" (click)="removeTarget.set(null)" [disabled]="busy()">
                {{ 'common.cancel' | transloco }}
              </button>
              <button class="ui-btn is-danger" type="button" (click)="remove(target)" [disabled]="busy()">
                {{ 'platform.users.delete' | transloco }}
              </button>
            </div>
          </div>
        </div>
      }

      @if (!loading()) {
        <div class="filters">
          <app-select
            [options]="filterOptions()"
            [value]="tenantFilter()"
            [ariaLabel]="'platform.users.tenant' | transloco"
            (valueChange)="tenantFilter.set($event)"
          />
          <p class="count" dir="ltr">
            {{ 'platform.users.count' | transloco: { shown: shown(), total: userTotal() } }}
          </p>
        </div>
      }

      @if (loading()) {
        <p class="ui-note">{{ 'common.loading' | transloco }}</p>
      } @else if (!visibleRows().length) {
        <p class="ui-panel ui-empty">{{ 'platform.users.empty' | transloco }}</p>
      } @else {
        <div class="ui-table-wrap">
          <table class="ui-table">
            <thead>
              <tr>
                <th scope="col">{{ 'platform.users.email' | transloco }}</th>
                <th scope="col">{{ 'platform.users.name' | transloco }}</th>
                <th scope="col">{{ 'platform.users.tenant' | transloco }}</th>
                <th scope="col">{{ 'platform.users.role' | transloco }}</th>
                <th scope="col">{{ 'platform.users.locale' | transloco }}</th>
                <th scope="col">{{ 'platform.users.created' | transloco }}</th>
                <th scope="col">{{ 'common.actions' | transloco }}</th>
              </tr>
            </thead>
            <tbody>
              @for (row of visibleRows(); track row.userId) {
                <tr>
                  <td dir="ltr"><code>{{ row.email }}</code></td>
                  <td>{{ row.displayName }}</td>
                  <td>{{ row.tenantName || '—' }}</td>
                  <td>
                    <app-select
                      [options]="roleOptions"
                      [value]="row.role"
                      [busy]="busy() || pendingId() === row.userId"
                      [ariaLabel]="('platform.users.role' | transloco) + ' — ' + row.email"
                      (valueChange)="changeRole(row, $event)"
                    />
                  </td>
                  <td>
                    <app-select
                      [options]="localeOptions"
                      [value]="row.locale"
                      [busy]="busy() || pendingId() === row.userId"
                      [ariaLabel]="('platform.users.locale' | transloco) + ' — ' + row.email"
                      (valueChange)="changeLocale(row, $event)"
                    />
                  </td>
                  <td dir="ltr">{{ formatDate(row.createdAt) }}</td>
                  <td>
                    <button
                      class="ui-btn is-small is-danger"
                      type="button"
                      (click)="removeTarget.set(row)"
                      [disabled]="busy() || !row.tenantId"
                    >
                      {{ 'platform.users.delete' | transloco }}
                    </button>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    </section>
  `,
  styles: `
    .filters {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.75rem;
      margin-block: 0 0.75rem;
    }

    .filters app-select {
      inline-size: min(18rem, 100%);
    }

    .count {
      margin: 0;
      color: var(--app-text-muted);
      font-size: 0.8125rem;
      font-variant-numeric: tabular-nums;
    }
  `,
})
export class PlatformUsersPage implements OnInit {
  private readonly api = inject(PlatformApi);
  private readonly notice = inject(NoticeService);
  private readonly i18n = inject(TranslocoService);
  private readonly fb = inject(FormBuilder);
  private readonly emailInput = viewChild<ElementRef<HTMLInputElement>>('createEmail');

  /** The staff role is never offered: it is the admins page's product. */
  readonly roleOptions: readonly SelectOption[] = [
    { value: 'viewer', labelKey: 'roles.viewer' },
    { value: 'tenant_admin', labelKey: 'roles.tenantAdmin' },
  ];
  readonly localeOptions: readonly SelectOption[] = [
    { value: 'ar', labelKey: 'locale.ar' },
    { value: 'en', labelKey: 'locale.en' },
  ];

  readonly rows = signal<PlatformUserRow[]>([]);
  readonly userTotal = signal(0);
  readonly tenants = signal<FleetTenant[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiProblem | null>(null);
  readonly creating = signal(false);
  readonly creatingBusy = signal(false);
  readonly busy = signal(false);
  /** The one row whose write is in flight (never the whole table). */
  readonly pendingId = signal<string | null>(null);
  readonly removeTarget = signal<PlatformUserRow | null>(null);
  /** Empty string = every workspace; the door has no tenant filter, so this is local. */
  readonly tenantFilter = signal('');

  readonly form = this.fb.nonNullable.group({
    tenant: ['', Validators.required],
    email: ['', [Validators.required, Validators.email]],
    displayName: ['', Validators.required],
    role: ['viewer'],
    locale: ['en'],
    password: ['', [Validators.required, Validators.minLength(8)]],
  });

  readonly tenantOptions = computed<readonly SelectOption[]>(() =>
    this.tenants().map((tenant) => ({ value: tenant.tenantId, label: tenant.name })),
  );

  readonly filterOptions = computed<readonly SelectOption[]>(() => [
    { value: '', labelKey: 'platform.users.allTenants' },
    ...this.tenantOptions(),
  ]);

  readonly visibleRows = computed(() => {
    const tenant = this.tenantFilter();
    return tenant ? this.rows().filter((row) => row.tenantId === tenant) : this.rows();
  });

  readonly shown = computed(() => this.visibleRows().length);

  ngOnInit(): void {
    this.load();
    this.loadTenants();
  }

  /** `quiet` refreshes in place, so a save does not blink the table it confirmed. */
  load(quiet = false): void {
    if (!quiet) this.loading.set(true);
    this.api.users().subscribe({
      next: (page) => {
        this.rows.set(page.items);
        this.userTotal.set(page.total);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(describeApiError(error));
        if (!quiet) this.rows.set([]);
        this.loading.set(false);
      },
    });
  }

  /** The filter is fed by the fleet read the console already owns. */
  private loadTenants(): void {
    this.api.fleet().subscribe({
      next: (tenants) => this.tenants.set(tenants),
      error: () => this.tenants.set([]),
    });
  }

  openCreate(): void {
    this.error.set(null);
    this.form.reset({
      tenant: this.tenantFilter() || (this.tenants()[0]?.tenantId ?? ''),
      email: '',
      displayName: '',
      role: 'viewer',
      locale: 'en',
      password: '',
    });
    this.creating.set(true);
    setTimeout(() => this.emailInput()?.nativeElement.focus());
  }

  closeCreate(): void {
    if (this.creatingBusy()) return;
    this.creating.set(false);
    this.error.set(null);
  }

  create(): void {
    if (this.form.invalid || this.creatingBusy()) return;
    this.creatingBusy.set(true);
    this.error.set(null);

    const value = this.form.getRawValue();
    this.api
      .createUser(value.tenant, {
        email: value.email,
        displayName: value.displayName,
        roleCode: value.role,
        password: value.password,
        locale: value.locale,
      })
      .subscribe({
        next: () => {
          this.creatingBusy.set(false);
          this.creating.set(false);
          this.notice.show('toast.created', 'success');
          this.load(true);
        },
        error: (error: unknown) => {
          this.creatingBusy.set(false);
          this.error.set(describeApiError(error));
          this.notice.show(describeApiError(error).key, 'error');
        },
      });
  }

  changeRole(row: PlatformUserRow, role: string): void {
    const tenantId = row.tenantId;
    if (!tenantId || role === row.role || this.pendingId()) return;

    const previous = row.role;
    this.pendingId.set(row.userId);
    this.error.set(null);
    this.patchRow(row.userId, { role });

    this.api.setUserRole(tenantId, row.userId, role).subscribe({
      next: () => {
        this.pendingId.set(null);
        this.notice.show('toast.roleChanged', 'success');
        this.load(true); // the row's role is the server's answer, not the select's
      },
      error: (error: unknown) => {
        // a refusal must not leave the select showing a value the door rejected
        this.patchRow(row.userId, { role: previous });
        this.failedMutation(error);
      },
    });
  }

  changeLocale(row: PlatformUserRow, locale: string): void {
    const tenantId = row.tenantId;
    if (!tenantId || locale === row.locale || this.pendingId()) return;

    const previous = row.locale;
    this.pendingId.set(row.userId);
    this.error.set(null);
    this.patchRow(row.userId, { locale });

    this.api.setUserLocale(tenantId, row.userId, locale).subscribe({
      next: () => {
        this.pendingId.set(null);
        this.notice.show('toast.localeChanged', 'success');
        this.load(true);
      },
      error: (error: unknown) => {
        this.patchRow(row.userId, { locale: previous });
        this.failedMutation(error);
      },
    });
  }

  remove(row: PlatformUserRow): void {
    if (!row.tenantId) return;

    this.busy.set(true);
    this.error.set(null);
    this.api.deleteUser(row.tenantId, row.userId).subscribe({
      next: () => {
        this.removeTarget.set(null);
        this.notice.show('toast.removed', 'success');
        this.busy.set(false);
        this.load(true);
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.failedMutation(error);
      },
    });
  }

  formatDate(iso: string): string {
    const date = new Date(iso);
    if (Number.isNaN(date.getTime())) return '';
    return new Intl.DateTimeFormat(this.i18n.getActiveLang(), { dateStyle: 'medium' }).format(date);
  }

  private patchRow(userId: string, patch: Partial<PlatformUserRow>): void {
    this.rows.update((rows) =>
      rows.map((row) => (row.userId === userId ? { ...row, ...patch } : row)),
    );
  }

  private failedMutation(error: unknown): void {
    const problem = describeApiError(error);
    this.busy.set(false);
    this.pendingId.set(null);
    this.error.set(problem);
    this.notice.show(problem.key, 'error');
    this.load(true);
  }
}
