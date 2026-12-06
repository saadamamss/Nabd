import { Component, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { catchError, throwError } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { AppLocale } from '../../core/auth/auth.models';
import { describeApiError } from '../../core/api/api-error';
import { SignupApi } from '../../core/api/signup.service';
import { LocaleService } from '../../core/i18n/locale.service';
import { NoticeService } from '../../core/ui/notice.service';

const MAX_SLUG = 40;

/** Four hex characters are enough to escape a collision the user cannot see. */
const SUFFIX_HEX = 4;

function hex(length: number): string {
  const bytes = new Uint8Array(Math.ceil(length / 2));
  // Browsers and the test runner both expose Web Crypto; the fallback only
  // keeps an exotic host from turning a workspace name into a crash.
  if (globalThis.crypto?.getRandomValues) globalThis.crypto.getRandomValues(bytes);
  else for (let i = 0; i < bytes.length; i += 1) bytes[i] = Math.floor(Math.random() * 256);

  return Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0'))
    .join('')
    .slice(0, length);
}

/**
 * The workspace slug is derived, never asked (spec 01 D1): nothing reads it but
 * the uniqueness key (`GET /tenants/{id}` takes the uuid), so a Latin "address"
 * field would be friction for Arabic-first users. A name with no ASCII gets a
 * random one; a collision is retried once with a suffix and stays invisible.
 */
export function slugFor(name: string): string {
  const latin = name
    .normalize('NFKD')
    .replace(/[\u0300-\u036f]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, MAX_SLUG)
    .replace(/-+$/g, '');

  return latin || `ws-${hex(6)}`;
}

function isSlugTaken(error: unknown): boolean {
  if (!(error instanceof HttpErrorResponse)) return false;
  const body = error.error as { code?: unknown } | null;
  return body?.code === 'identity:slug_taken';
}

@Component({
  selector: 'app-signup',
  imports: [ReactiveFormsModule, RouterLink, TranslocoPipe],
  templateUrl: './signup.html',
  styleUrl: './signup.scss',
})
export class SignupPage {
  private readonly api = inject(SignupApi);
  private readonly auth = inject(AuthService);
  private readonly locale = inject(LocaleService);
  private readonly notice = inject(NoticeService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  /**
   * The URL is the language contract (spec 01 D2): a landing on another origin
   * cannot share storage, so its CTA appends `?lang=`. Anything but Arabic
   * boots English, which is also the app's default for a bare visit.
   */
  readonly lang: AppLocale =
    this.route.snapshot.queryParamMap.get('lang') === 'ar' ? 'ar' : 'en';

  readonly form = inject(FormBuilder).nonNullable.group({
    name: ['', [Validators.required]],
    displayName: ['', [Validators.required]],
    email: ['', [Validators.required, Validators.email]],
    // The server's rule, shown before submit (D4): 8+ characters, no meter.
    password: ['', [Validators.required, Validators.minLength(8)]],
  });

  readonly submitting = signal(false);
  readonly errorKey = signal<string | null>(null);

  constructor() {
    this.locale.use(this.lang);
  }

  submit(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    if (this.submitting()) return;

    this.submitting.set(true);
    this.errorKey.set(null);

    const base = slugFor(this.form.getRawValue().name);

    this.api
      .register(this.request(base))
      .pipe(
        catchError((error: unknown) => {
          if (!isSlugTaken(error)) return throwError(() => error);
          return this.api.register(this.request(`${base}-${hex(SUFFIX_HEX)}`));
        }),
      )
      .subscribe({
        next: () => this.signIn(),
        error: (error: unknown) => {
          this.submitting.set(false);
          this.errorKey.set(describeApiError(error).key);
        },
      });
  }

  private request(slug: string) {
    const value = this.form.getRawValue();
    return {
      name: value.name,
      slug,
      adminEmail: value.email,
      adminDisplayName: value.displayName,
      adminPassword: value.password,
      adminLocale: this.lang,
    };
  }

  /**
   * The registration answer carries no token (D3), so the page signs in with
   * the credentials it just created. If that second door fails the workspace
   * still exists: say so on /login and never create a second one.
   */
  private signIn(): void {
    const { email, password } = this.form.getRawValue();

    this.auth.login(email, password).subscribe({
      next: (response) => {
        this.locale.adoptLoginLocale(response.user.locale);
        void this.router.navigateByUrl('/overview');
      },
      error: () => {
        this.submitting.set(false);
        this.notice.show('signup.workspaceReady');
        void this.router.navigateByUrl('/login');
      },
    });
  }
}
