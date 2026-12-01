import { Component, ElementRef, inject, OnInit, signal, viewChild } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ApiProblem, describeApiError } from '../../core/api/api-error';
import { PlatformAdminRow, PlatformApi } from '../../core/api/platform.service';
import { AuthService } from '../../core/auth/auth.service';
import { NoticeService } from '../../core/ui/notice.service';
import { SelectComponent, type SelectOption } from '../../core/ui/select';

/**
 * P5 spec 09b S7c — the staff accounts, over S5's doors.
 *
 * The page never forms a password: an invitation creates a NULL-hash row and the
 * shared reset email sets its first one. A row that never used that link says so
 * by offering "resend invitation", which calls the same shared reset door
 * (`/auth/reset-password`) — no second server route, and no dead end when the
 * first email was lost (S5's `created+invite_failed`).
 *
 * The last admin is the database's rule (`identity:last_admin`). The page renders
 * it as a sentence with no raw code, because the shared map's wording says
 * "workspace admin" — right on the people page, wrong for staff.
 */
@Component({
  selector: 'app-platform-admins',
  imports: [NgTemplateOutlet, ReactiveFormsModule, RouterLink, SelectComponent, TranslocoPipe],
  template: `
    <section class="ui-page">
      <header class="ui-head">
        <div>
          <span class="ui-kicker">{{ 'nav.platform' | transloco }}</span>
          <h1 class="ui-title">{{ 'platform.admins.title' | transloco }}</h1>
          <p class="ui-sub">{{ 'platform.admins.body' | transloco }}</p>
        </div>
        <div class="ui-actions">
          <a class="ui-btn" routerLink="/platform">{{ 'common.back' | transloco }}</a>
          <button class="ui-btn is-primary" type="button" (click)="openInvite()">
            {{ 'platform.admins.invite' | transloco }}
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

      @if (!inviting() && !editing() && !removeTarget()) {
        <ng-container *ngTemplateOutlet="problem" />
      }

      @if (inviting()) {
        <div class="ui-overlay" role="presentation" (keydown.escape)="closeInvite()">
          <div class="ui-dialog" role="dialog" aria-modal="true" aria-labelledby="invite-admin">
            <h2 id="invite-admin">{{ 'platform.admins.invite' | transloco }}</h2>
            <ng-container *ngTemplateOutlet="problem" />
            <form [formGroup]="inviteForm" (ngSubmit)="invite()">
              <div class="ui-grid">
                <label class="ui-field">
                  <span>{{ 'platform.users.email' | transloco }}</span>
                  <input #inviteEmail type="email" formControlName="email" autocomplete="off" required />
                </label>
                <label class="ui-field">
                  <span>{{ 'platform.users.name' | transloco }}</span>
                  <input type="text" formControlName="displayName" required />
                </label>
                <div class="ui-field">
                  <span>{{ 'platform.users.locale' | transloco }}</span>
                  <app-select
                    formControlName="locale"
                    [options]="localeOptions"
                    [ariaLabel]="'platform.users.locale' | transloco"
                  />
                </div>
              </div>
              <div class="ui-actions">
                <button class="ui-btn" type="button" (click)="closeInvite()" [disabled]="inviteBusy()">
                  {{ 'common.cancel' | transloco }}
                </button>
                <button class="ui-btn is-primary" type="submit" [disabled]="inviteForm.invalid || inviteBusy()">
                  {{ (inviteBusy() ? 'common.saving' : 'platform.admins.invite') | transloco }}
                </button>
              </div>
            </form>
          </div>
        </div>
      }

      @if (editing(); as target) {
        <div class="ui-overlay" role="presentation" (keydown.escape)="closeEdit()">
          <div class="ui-dialog" role="dialog" aria-modal="true" aria-labelledby="edit-admin">
            <h2 id="edit-admin">{{ 'platform.admins.edit' | transloco }}</h2>
            <p class="ui-note" dir="ltr"><code>{{ target.email }}</code></p>
            <ng-container *ngTemplateOutlet="problem" />
            <form [formGroup]="editForm" (ngSubmit)="saveEdit(target)">
              <div class="ui-grid">
                <label class="ui-field">
                  <span>{{ 'platform.users.name' | transloco }}</span>
                  <input type="text" formControlName="displayName" required />
                </label>
                <div class="ui-field">
                  <span>{{ 'platform.users.locale' | transloco }}</span>
                  <app-select
                    formControlName="locale"
                    [options]="localeOptions"
                    [ariaLabel]="'platform.users.locale' | transloco"
                  />
                </div>
              </div>
              <div class="ui-actions">
                <button class="ui-btn" type="button" (click)="closeEdit()" [disabled]="editBusy()">
                  {{ 'common.cancel' | transloco }}
                </button>
                <button class="ui-btn is-primary" type="submit" [disabled]="editForm.invalid || editBusy()">
                  {{ (editBusy() ? 'common.saving' : 'common.save') | transloco }}
                </button>
              </div>
            </form>
          </div>
        </div>
      }

      @if (removeTarget(); as target) {
        <div class="ui-overlay" role="presentation">
          <div class="ui-dialog" role="dialog" aria-modal="true" aria-labelledby="remove-admin">
            <h2 id="remove-admin">{{ 'platform.admins.delete' | transloco }}</h2>
            <p class="ui-note">{{ 'platform.admins.deleteBody' | transloco: { email: target.email } }}</p>
            <ng-container *ngTemplateOutlet="problem" />
            <div class="ui-actions">
              <button class="ui-btn" type="button" (click)="removeTarget.set(null)" [disabled]="busy()">
                {{ 'common.cancel' | transloco }}
              </button>
              <button class="ui-btn is-danger" type="button" (click)="remove(target)" [disabled]="busy()">
                {{ 'platform.admins.delete' | transloco }}
              </button>
            </div>
          </div>
        </div>
      }

      @if (loading()) {
        <p class="ui-note">{{ 'common.loading' | transloco }}</p>
      } @else if (!rows().length) {
        <p class="ui-panel ui-empty">{{ 'common.empty' | transloco }}</p>
      } @else {
        <div class="ui-table-wrap">
          <table class="ui-table">
            <thead>
              <tr>
                <th scope="col">{{ 'platform.users.email' | transloco }}</th>
                <th scope="col">{{ 'platform.users.name' | transloco }}</th>
                <th scope="col">{{ 'platform.users.locale' | transloco }}</th>
                <th scope="col">{{ 'platform.users.created' | transloco }}</th>
                <th scope="col">{{ 'common.actions' | transloco }}</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.userId) {
                <tr>
                  <td dir="ltr"><code>{{ row.email }}</code></td>
                  <td>{{ row.displayName }}</td>
                  <td>{{ ('locale.' + row.locale) | transloco }}</td>
                  <td dir="ltr">{{ formatDate(row.createdAt) }}</td>
                  <td>
                    <div class="row-actions">
                      @if (!row.activated) {
                        <button
                          class="ui-btn is-small"
                          type="button"
                          (click)="resend(row)"
                          [disabled]="busy() || pendingId() === row.userId"
                        >
                          {{ 'platform.admins.resend' | transloco }}
                        </button>
                      }
                      <button class="ui-btn is-small" type="button" (click)="openEdit(row)">
                        {{ 'platform.admins.edit' | transloco }}
                      </button>
                      <button
                        class="ui-btn is-small is-danger"
                        type="button"
                        (click)="removeTarget.set(row)"
                        [disabled]="busy()"
                      >
                        {{ 'platform.admins.delete' | transloco }}
                      </button>
                    </div>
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
    .row-actions {
      display: flex;
      flex-wrap: wrap;
      gap: 0.4rem;
    }
  `,
})
export class PlatformAdminsPage implements OnInit {
  private readonly api = inject(PlatformApi);
  private readonly auth = inject(AuthService);
  private readonly notice = inject(NoticeService);
  private readonly i18n = inject(TranslocoService);
  private readonly fb = inject(FormBuilder);
  private readonly emailInput = viewChild<ElementRef<HTMLInputElement>>('inviteEmail');

  readonly localeOptions: readonly SelectOption[] = [
    { value: 'ar', labelKey: 'locale.ar' },
    { value: 'en', labelKey: 'locale.en' },
  ];

  readonly rows = signal<PlatformAdminRow[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiProblem | null>(null);
  readonly inviting = signal(false);
  readonly inviteBusy = signal(false);
  readonly editing = signal<PlatformAdminRow | null>(null);
  readonly editBusy = signal(false);
  readonly removeTarget = signal<PlatformAdminRow | null>(null);
  readonly busy = signal(false);
  /** The one row whose write is in flight (never the whole table). */
  readonly pendingId = signal<string | null>(null);

  readonly inviteForm = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    displayName: ['', Validators.required],
    locale: ['en'],
  });

  readonly editForm = this.fb.nonNullable.group({
    displayName: ['', Validators.required],
    locale: ['en'],
  });

  ngOnInit(): void {
    this.load();
  }

  /** `quiet` refreshes in place, so a save does not blink the table it confirmed. */
  load(quiet = false): void {
    if (!quiet) this.loading.set(true);
    this.api.admins().subscribe({
      next: (rows) => {
        this.rows.set(rows);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(describeApiError(error));
        if (!quiet) this.rows.set([]);
        this.loading.set(false);
      },
    });
  }

  openInvite(): void {
    this.error.set(null);
    this.inviteForm.reset({ email: '', displayName: '', locale: 'en' });
    this.inviting.set(true);
    setTimeout(() => this.emailInput()?.nativeElement.focus());
  }

  closeInvite(): void {
    if (this.inviteBusy()) return;
    this.inviting.set(false);
    this.error.set(null);
  }

  invite(): void {
    if (this.inviteForm.invalid || this.inviteBusy()) return;
    this.inviteBusy.set(true);
    this.error.set(null);

    this.api.inviteAdmin(this.inviteForm.getRawValue()).subscribe({
      next: () => {
        this.inviteBusy.set(false);
        this.inviting.set(false);
        this.notice.show('platform.admins.invited', 'success');
        this.load(true);
      },
      error: (error: unknown) => {
        this.inviteBusy.set(false);
        const problem = describeApiError(error);
        this.error.set(problem);
        this.notice.show(problem.key, 'error');
      },
    });
  }

  openEdit(row: PlatformAdminRow): void {
    this.error.set(null);
    this.editForm.reset({ displayName: row.displayName, locale: row.locale });
    this.editing.set(row);
  }

  closeEdit(): void {
    if (this.editBusy()) return;
    this.editing.set(null);
    this.error.set(null);
  }

  saveEdit(target: PlatformAdminRow): void {
    if (this.editForm.invalid || this.editBusy()) return;
    this.editBusy.set(true);
    this.error.set(null);

    this.api.updateAdmin(target.userId, this.editForm.getRawValue()).subscribe({
      next: () => {
        this.editBusy.set(false);
        this.editing.set(null);
        this.notice.show('platform.admins.saved', 'success');
        this.load(true);
      },
      error: (error: unknown) => {
        this.editBusy.set(false);
        const problem = describeApiError(error);
        this.error.set(problem);
        this.notice.show(problem.key, 'error');
      },
    });
  }

  /** The shared reset door: realm-blind, and the address names exactly one row. */
  resend(row: PlatformAdminRow): void {
    if (this.pendingId()) return;
    this.pendingId.set(row.userId);
    this.error.set(null);

    this.auth.requestReset(row.email).subscribe({
      next: () => {
        this.pendingId.set(null);
        this.notice.show('platform.admins.invited', 'success');
      },
      error: (error: unknown) => {
        const problem = describeApiError(error);
        this.pendingId.set(null);
        this.error.set(problem);
        this.notice.show(problem.key, 'error');
      },
    });
  }

  remove(row: PlatformAdminRow): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);

    this.api.deleteAdmin(row.userId).subscribe({
      next: () => {
        this.removeTarget.set(null);
        this.busy.set(false);
        this.notice.show('toast.removed', 'success');
        this.load(true);
      },
      error: (error: unknown) => this.failedMutation(error),
    });
  }

  formatDate(iso: string): string {
    const date = new Date(iso);
    if (Number.isNaN(date.getTime())) return '';
    return new Intl.DateTimeFormat(this.i18n.getActiveLang(), { dateStyle: 'medium' }).format(date);
  }

  /**
   * `identity:last_admin` is the SAME code the people page meets, and the shared
   * map says "workspace admin" for it. Here it becomes the staff sentence, with
   * no raw code under it (T7.8).
   */
  private failedMutation(error: unknown): void {
    const problem = describeApiError(error);
    const shown: ApiProblem =
      problem.code === 'identity:last_admin'
        ? { code: null, key: 'errors.platformLastAdmin' }
        : problem;

    this.busy.set(false);
    this.error.set(shown);
    this.notice.show(shown.key, 'error');
    this.load(true);
  }
}
