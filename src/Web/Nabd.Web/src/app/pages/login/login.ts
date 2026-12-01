import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { AuthService } from '../../core/auth/auth.service';
import { LocaleService } from '../../core/i18n/locale.service';

function errorCode(error: HttpErrorResponse): string | null {
  const body: unknown = error.error;
  if (body && typeof body === 'object' && 'code' in body) {
    const code = (body as { code: unknown }).code;
    return typeof code === 'string' ? code : null;
  }
  return null;
}

@Component({
  selector: 'app-login',
  imports: [ReactiveFormsModule, RouterLink, TranslocoPipe],
  templateUrl: './login.html',
  styleUrl: './login.scss',
})
export class LoginPage {
  private readonly auth = inject(AuthService);
  readonly locale = inject(LocaleService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  readonly form = inject(FormBuilder).nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    password: ['', [Validators.required]],
  });

  readonly submitting = signal(false);
  readonly errorKey = signal<string | null>(null);

  submit(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    this.submitting.set(true);
    this.errorKey.set(null);

    const { email, password } = this.form.getRawValue();
    const call = this.isPlatform
      ? this.auth.platformLogin(email, password)
      : this.auth.login(email, password);

    call.subscribe({
      next: (response) => {
        // A language chosen on this page follows the user in; otherwise the
        // account's stored locale boots the shell before any page data loads.
        this.locale.adoptLoginLocale(response.user.locale);
        void this.router.navigateByUrl(this.returnUrl());
      },
      error: (error: unknown) => {
        this.submitting.set(false);
        this.errorKey.set(this.keyFor(error));
      },
    });
  }

  private keyFor(error: unknown): string {
    if (!(error instanceof HttpErrorResponse)) return 'errors.unexpected';
    if (error.status === 0) return 'errors.network';
    if (error.status === 429) return 'auth.backoff';

    const code = errorCode(error);
    if (code === 'identity:tenant_disabled') return 'auth.tenantDisabled';
    if (error.status === 401 || code === 'identity:invalid_credentials') return 'auth.invalid';

    return 'errors.unexpected';
  }

  /** One component, two doors: the route's `data.realm`, never the address typed in. */
  private get isPlatform(): boolean {
    return this.route.snapshot.data['realm'] === 'platform';
  }

  /** Only same-app absolute paths are honoured — never `//host` or a full URL. */
  private returnUrl(): string {
    const value = this.route.snapshot.queryParamMap.get('returnUrl');
    if (value && value.startsWith('/') && !value.startsWith('//')) return value;
    return this.isPlatform ? '/platform' : '/overview';
  }
}
