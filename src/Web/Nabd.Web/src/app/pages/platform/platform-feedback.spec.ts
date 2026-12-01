import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideTestTransloco } from '../../testing/test-transloco';
import { DICTIONARIES } from '../../testing/test-dictionaries';
import { PlatformFeedbackPage } from './platform-feedback';

// P5 spec 09 S3 (`D-fb-screen`) — the owner's read over spec 06's existing door.
// Facts: the screen prints `shown of total` (a page is never mistaken for the
// table), rows carry the STAMPED author and the real message, the empty and
// refusal states are localized and retryable, and no write exists here.

const PAGE = {
  items: [
    {
      id: 'f1',
      tenantName: 'Load Referee',
      authorEmail: 'owner@nabd.test',
      authorDisplayName: 'Owner Platform',
      page: '/alerts',
      locale: 'ar',
      message: 'The alert feed needs a quieter header.',
      contactEmail: 'owner@nabd.test',
      createdAt: '2026-11-27T09:30:00Z',
    },
    {
      id: 'f2',
      tenantName: 'tenanta',
      authorEmail: 'deleted@nabd.test',
      authorDisplayName: null,
      page: '/settings/account',
      locale: 'en',
      message: 'Password change should say why it failed.',
      createdAt: '2026-11-26T08:00:00Z',
    },
  ],
  total: 37,
};

interface Harness {
  fixture: ComponentFixture<PlatformFeedbackPage>;
  http: HttpTestingController;
  host: HTMLElement;
}

async function setup(): Promise<Harness> {
  TestBed.configureTestingModule({
    imports: [PlatformFeedbackPage],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      ...provideTestTransloco(),
    ],
  });

  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(PlatformFeedbackPage);
  fixture.detectChanges();
  http.expectOne('/api/v1/platform/feedback?limit=50').flush(PAGE);
  await fixture.whenStable();
  fixture.detectChanges();

  return { fixture, http, host: fixture.nativeElement as HTMLElement };
}

describe('PlatformFeedbackPage', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController, null)?.verify();
  });

  it('reads the existing door and prints shown-of-total, never the page as the count', async () => {
    const { host } = await setup();

    const text = host.textContent ?? '';
    expect(text).toContain('2 of 37');
    expect(text).toContain('Load Referee');
    expect(text).toContain('tenanta');

    // the stamped author, and the fallback to the email when no name was stamped
    expect(text).toContain('Owner Platform');
    expect(text).toContain('owner@nabd.test');
    expect(text).toContain('deleted@nabd.test');

    // the message itself and the page it came from
    expect(text).toContain('The alert feed needs a quieter header.');
    expect(text).toContain('/alerts');
    expect(text).toContain('/settings/account');

    const count = host.querySelector('.count') as HTMLElement;
    expect(count.getAttribute('dir')).toBe('ltr');
  });

  it('has no write affordance: this screen reads feedback, it does not answer it', async () => {
    const { host } = await setup();

    const buttons = [...host.querySelectorAll('button')].map((button) =>
      (button.textContent ?? '').trim(),
    );
    expect(buttons).toEqual(['Refresh']);
    expect(host.querySelectorAll('input, textarea').length).toBe(0);
  });

  it('shows the localized empty state', async () => {
    TestBed.configureTestingModule({
      imports: [PlatformFeedbackPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        ...provideTestTransloco(),
      ],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PlatformFeedbackPage);
    fixture.detectChanges();

    http.expectOne('/api/v1/platform/feedback?limit=50').flush({ items: [], total: 0 });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent ?? '').toContain('No feedback has been sent yet.');
  });

  it('surfaces a refusal with its own line and offers a retry that refetches', async () => {
    TestBed.configureTestingModule({
      imports: [PlatformFeedbackPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        ...provideTestTransloco(),
      ],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PlatformFeedbackPage);
    fixture.detectChanges();

    http
      .expectOne('/api/v1/platform/feedback?limit=50')
      .flush({ code: 'identity:forbidden' }, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    fixture.detectChanges();

    const host = fixture.nativeElement as HTMLElement;
    expect(fixture.componentInstance.error()?.key).toBe('errors.forbidden');
    expect(host.textContent ?? '').toContain('Your role does not allow this action.');

    const retry = [...host.querySelectorAll('button')].find(
      (button) => button.textContent?.trim() === 'Try again',
    ) as HTMLButtonElement;
    retry.click();
    http.expectOne('/api/v1/platform/feedback?limit=50').flush(PAGE);
    await fixture.whenStable();

    expect(fixture.componentInstance.error()).toBeNull();
    expect(fixture.componentInstance.page().total).toBe(37);
  });

  it('keeps the feedback keys complete in both dictionaries', () => {
    const en = DICTIONARIES['en'] as unknown as { platform: { feedback: Record<string, unknown> } };
    const ar = DICTIONARIES['ar'] as unknown as { platform: { feedback: Record<string, unknown> } };

    expect(Object.keys(ar.platform.feedback).sort()).toEqual(
      Object.keys(en.platform.feedback).sort(),
    );
    for (const [key, value] of Object.entries(en.platform.feedback)) {
      expect(typeof value, `en.platform.feedback.${key}`).toBe('string');
      expect(typeof ar.platform.feedback[key], `ar.platform.feedback.${key}`).toBe('string');
    }
  });
});
