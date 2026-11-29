import { Component, inject, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ApiProblem, describeApiError } from '../../core/api/api-error';
import { PlatformApi, PlatformFeedbackList } from '../../core/api/platform.service';

/**
 * `D-fb-screen` (P5 spec 09 S3, K10): the owner's feedback, on the console.
 *
 * The read door already exists (spec 06 S3) — this is its screen and nothing
 * else: no server change, no migration. Rows arrive newest-first with the
 * STAMPED author (the message outlives a deleted account), and the header
 * prints `shown of total` so a page size can never pass for the table's count.
 */
@Component({
  selector: 'app-platform-feedback',
  imports: [RouterLink, TranslocoPipe],
  template: `
    <section class="ui-page">
      <header class="ui-head">
        <div>
          <span class="ui-kicker">{{ 'nav.platform' | transloco }}</span>
          <h1 class="ui-title">{{ 'platform.feedback.title' | transloco }}</h1>
          <p class="ui-sub">{{ 'platform.feedback.body' | transloco }}</p>
        </div>
        <div class="ui-actions">
          <a class="ui-btn" routerLink="/platform">{{ 'platform.feedback.back' | transloco }}</a>
          <button class="ui-btn" type="button" (click)="load()" [disabled]="loading()">
            {{ (loading() ? 'common.loading' : 'platform.feedback.refresh') | transloco }}
          </button>
        </div>
      </header>

      @if (error(); as problem) {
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

      @if (loading()) {
        <p class="ui-note">{{ 'common.loading' | transloco }}</p>
      } @else if (!page().items.length) {
        <p class="ui-panel ui-empty">{{ 'platform.feedback.empty' | transloco }}</p>
      } @else {
        <p class="count" dir="ltr">
          {{
            'platform.feedback.count'
              | transloco: { shown: page().items.length, total: formatNumber(page().total) }
          }}
        </p>

        <div class="ui-table-wrap">
          <table class="ui-table">
            <thead>
              <tr>
                <th scope="col">{{ 'platform.feedback.workspace' | transloco }}</th>
                <th scope="col">{{ 'platform.feedback.author' | transloco }}</th>
                <th scope="col">{{ 'platform.feedback.page' | transloco }}</th>
                <th scope="col">{{ 'platform.feedback.received' | transloco }}</th>
                <th scope="col">{{ 'platform.feedback.message' | transloco }}</th>
              </tr>
            </thead>
            <tbody>
              @for (row of page().items; track row.id) {
                <tr>
                  <td>{{ row.tenantName }}</td>
                  <td>
                    <strong>{{ row.authorDisplayName || row.authorEmail }}</strong>
                    @if (row.authorDisplayName) {
                      <div class="ui-hint">{{ row.authorEmail }}</div>
                    }
                  </td>
                  <td dir="ltr"><code>{{ row.page }}</code></td>
                  <td dir="ltr">{{ formatDate(row.createdAt) }}</td>
                  <td class="message">
                    {{ row.message }}
                    @if (row.contactEmail) {
                      <div class="ui-hint">{{ row.contactEmail }}</div>
                    }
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
    .count {
      margin-block: 0 0.75rem;
      color: var(--app-text-muted);
      font-size: 0.8125rem;
      font-variant-numeric: tabular-nums;
    }

    .message {
      min-inline-size: 16rem;
      white-space: pre-wrap;
    }
  `,
})
export class PlatformFeedbackPage implements OnInit {
  private readonly api = inject(PlatformApi);
  private readonly i18n = inject(TranslocoService);

  readonly page = signal<PlatformFeedbackList>({ items: [], total: 0 });
  readonly loading = signal(true);
  readonly error = signal<ApiProblem | null>(null);

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.api.feedback().subscribe({
      next: (page) => {
        this.page.set(page);
        this.error.set(null);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(describeApiError(error));
        this.loading.set(false);
      },
    });
  }

  /** ASCII grouping on purpose: the count stays numeric-LTR in RTL layouts. */
  formatNumber(value: number): string {
    return new Intl.NumberFormat('en-US').format(value);
  }

  formatDate(iso: string): string {
    const date = new Date(iso);
    if (Number.isNaN(date.getTime())) return '';
    return new Intl.DateTimeFormat(this.i18n.getActiveLang(), {
      dateStyle: 'medium',
      timeStyle: 'short',
    }).format(date);
  }
}
