import { Component, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { describeApiError } from '../../core/api/api-error';
import { normalizeLocale } from '../../core/auth/auth.models';
import { AuthService } from '../../core/auth/auth.service';
import { LocaleService } from '../../core/i18n/locale.service';
import { NoticeService } from '../../core/ui/notice.service';
import { SelectComponent, type SelectOption } from '../../core/ui/select';

const WRONG_CURRENT = 'identity:invalid_credentials';

function codeOf(error: unknown): string | null {
  if (!(error instanceof HttpErrorResponse)) return null;
  const body: unknown = error.error;
  if (body && typeof body === 'object' && 'code' in body) {
    const code = (body as { code: unknown }).code;
    if (typeof code === 'string') return code;
  }
  return null;
}

/**
 * P5 spec 09b S7c — the staff realm's own settings: the password and the
 * language. Both doors are realm-blind (`/auth/password`, `/auth/locale`), so
 * neither URL carries a tenant or a user id.
 *
 * A changed password revokes every refresh token server-side, exactly as on the
 * customer account page: staying "signed in" would lie for up to 15 minutes, so
 * the screen signs out honestly (no `/logout` — the cookie is already dead).
 */
@Component({
  selector: 'app-platform-settings',
  imports: [ReactiveFormsModule, RouterLink, SelectComponent, TranslocoPipe],
  template: `
    <section class="ui-page">
      <header class="ui-head">
        <div>
          <span class="ui-kicker">{{ 'nav.platform' | transloco }}</span>
          <h1 class="ui-title">{{ 'platform.settings.title' | transloco }}</h1>
        </div>
        <div class="ui-actions">
          <a class="ui-btn" routerLink="/platform">{{ 'common.back' | transloco }}</a>
        </div>
      </header>

      <div class="ui-panel panel">
        <h2>{{ 'platform.settings.password' | transloco }}</h2>
        <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
          <div class="ui-grid">
            <label class="ui-field">
              <span>{{ 'platform.settings.current' | transloco }}</span>
              <input
                type="password"
                formControlName="current"
                autocomplete="current-password"
                [attr.aria-invalid]="form.controls.current.invalid && form.controls.current.touched"
              />
            </label>
            <label class="ui-field">
              <span>{{ 'platform.settings.new' | transloco }}</span>
              <input
                type="password"
                formControlName="password"
                autocomplete="new-password"
                [attr.aria-invalid]="form.controls.password.invalid && form.controls.password.touched"
              />
              <small>{{ 'settings.passwordNote' | transloco }}</small>
            </label>
          </div>

          @if (passwordProblem(); as key) {
            <p class="form-error" role="alert">{{ key | transloco }}</p>
          }

          <div class="ui-actions">
            <button type="submit" class="ui-btn is-primary" [disabled]="saving()">
              {{ (saving() ? 'common.saving' : 'platform.settings.save') | transloco }}
            </button>
          </div>
        </form>
      </div>

      <div class="ui-panel panel">
        <h2>{{ 'platform.settings.language' | transloco }}</h2>
        <div class="language">
          <app-select
            [options]="localeOptions"
            [value]="locale.locale()"
            [busy]="localeBusy()"
            [ariaLabel]="'platform.settings.language' | transloco"
            (valueChange)="saveLocale($event)"
          />
        </div>
        @if (localeProblem(); as key) {
          <p class="form-error" role="alert">{{ key | transloco }}</p>
        }
      </div>
    </section>
  `,
  styles: `
    .panel {
      margin-block-end: 1rem;
    }

    .panel h2 {
      margin-block: 0 0.9rem;
      font-size: 1.05rem;
    }

    .language {
      max-inline-size: 18rem;
    }
  `,
})
export class PlatformSettingsPage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly notice = inject(NoticeService);
  readonly locale = inject(LocaleService);

  readonly form = inject(FormBuilder).nonNullable.group({
    current: ['', Validators.required],
    password: ['', [Validators.required, Validators.minLength(8)]],
  });

  readonly localeOptions: readonly SelectOption[] = [
    { value: 'ar', labelKey: 'locale.ar' },
    { value: 'en', labelKey: 'locale.en' },
  ];

  readonly saving = signal(false);
  readonly passwordProblem = signal<string | null>(null);
  readonly localeBusy = signal(false);
  readonly localeProblem = signal<string | null>(null);

  submit(): void {
    if (this.saving()) return;

    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const { current, password } = this.form.getRawValue();
    this.saving.set(true);
    this.passwordProblem.set(null);

    this.auth.changePassword(current, password).subscribe({
      next: () => {
        this.saving.set(false);
        this.form.reset({ current: '', password: '' });
        // the door revoked every refresh token: the local session must go too
        this.auth.clearLocal();
        this.notice.show('platform.settings.saved');
        void this.router.navigate(['/login']);
      },
      error: (error: unknown) => {
        this.saving.set(false);
        this.passwordProblem.set(
          codeOf(error) === WRONG_CURRENT ? 'settings.wrongCurrent' : describeApiError(error).key,
        );
      },
    });
  }

  /**
   * The language is applied first so the page answers immediately, then written
   * to the account by the realm-blind door; a refusal keeps the readable choice
   * and names the failure instead of silently reverting (as `LocaleService` does).
   */
  saveLocale(value: string): void {
    const next = normalizeLocale(value);
    if (this.localeBusy() || next === this.locale.locale()) return;

    this.localeProblem.set(null);
    this.locale.use(next);
    this.auth.updateLocale(next);
    this.localeBusy.set(true);

    this.auth.changeLocale(next).subscribe({
      next: () => {
        this.localeBusy.set(false);
        this.notice.show('toast.localeChanged', 'success');
      },
      error: (error: unknown) => {
        this.localeBusy.set(false);
        this.localeProblem.set(describeApiError(error).key);
      },
    });
  }
}
