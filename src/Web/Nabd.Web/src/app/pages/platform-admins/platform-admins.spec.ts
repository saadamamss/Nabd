import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { provideTestTransloco } from '../../testing/test-transloco';
import { PlatformAdminRow } from '../../core/api/platform.service';
import { NoticeService } from '../../core/ui/notice.service';
import { PlatformAdminsPage } from './platform-admins';

const LIST = '/api/v1/platform/admins';

const ROWS: PlatformAdminRow[] = [
  {
    userId: 'a1',
    email: 'owner@nabd.test',
    displayName: 'Owner',
    locale: 'en',
    createdAt: '2026-11-01T10:00:00Z',
    activated: true,
  },
  {
    userId: 'a2',
    email: 'new@nabd.test',
    displayName: 'New Staff',
    locale: 'ar',
    createdAt: '2026-11-02T10:00:00Z',
    activated: false,
  },
];

interface Harness {
  fixture: ComponentFixture<PlatformAdminsPage>;
  http: HttpTestingController;
  page: PlatformAdminsPage;
  host: HTMLElement;
}

function setup(): Harness {
  TestBed.configureTestingModule({
    imports: [PlatformAdminsPage],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      ...provideTestTransloco(),
    ],
  });

  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(PlatformAdminsPage);
  fixture.detectChanges();

  http.expectOne(LIST).flush(ROWS);
  fixture.detectChanges();

  return { fixture, http, page: fixture.componentInstance, host: fixture.nativeElement as HTMLElement };
}

function rowFor(host: HTMLElement, email: string): HTMLTableRowElement {
  return [...host.querySelectorAll<HTMLTableRowElement>('tbody tr')].find((row) =>
    row.textContent?.includes(email),
  )!;
}

function buttonText(row: HTMLElement): string[] {
  return [...row.querySelectorAll('button')].map((button) => button.textContent?.trim() ?? '');
}

describe('PlatformAdminsPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  it('T7.8 renders the last-admin refusal as a sentence, never the raw code', () => {
    const { fixture, host, http, page } = setup();

    page.removeTarget.set(ROWS[0]);
    fixture.detectChanges();
    page.remove(ROWS[0]);
    fixture.detectChanges();

    const call = http.expectOne(`${LIST}/a1`);
    expect(call.request.method).toBe('DELETE');
    call.flush({ code: 'identity:last_admin' }, { status: 409, statusText: 'Conflict' });
    // a refusal refetches: the list is still the server's truth
    http.expectOne(LIST).flush(ROWS);
    fixture.detectChanges();

    expect(host.textContent).toContain('This is the last platform admin. Invite someone else first.');
    // the shared map's tenant wording and the bare code must not be on screen
    expect(host.textContent).not.toContain('identity:last_admin');
    expect(host.textContent).not.toContain('last workspace admin');
  });

  it('T7.9 offers resend on an unactivated row and calls the shared reset door', () => {
    const { fixture, host, http, page } = setup();
    const notice = TestBed.inject(NoticeService);

    const unactivated = rowFor(host, 'new@nabd.test');
    expect(buttonText(unactivated)).toContain('Resend invitation');

    // an activated account has no invitation left to resend
    expect(buttonText(rowFor(host, 'owner@nabd.test'))).not.toContain('Resend invitation');

    const resend = [...unactivated.querySelectorAll('button')].find(
      (button) => button.textContent?.trim() === 'Resend invitation',
    )!;
    resend.click();
    fixture.detectChanges();

    const call = http.expectOne('/api/v1/auth/reset-password');
    expect(call.request.method).toBe('POST');
    expect(call.request.body).toEqual({ email: 'new@nabd.test' });
    call.flush(null, { status: 204, statusText: 'No Content' });
    fixture.detectChanges();

    expect(notice.notices().map((item) => item.key)).toContain('platform.admins.invited');
    expect(page.pendingId()).toBeNull();
  });

  it('invites with email, name and locale — there is no password field to fill', () => {
    const { fixture, host, http, page } = setup();

    page.openInvite();
    fixture.detectChanges();

    const dialog = host.querySelector('[role="dialog"]')!;
    expect(dialog.querySelectorAll('input[type="password"]').length).toBe(0);

    page.inviteForm.setValue({ email: 'second@nabd.test', displayName: 'Second Staff', locale: 'ar' });
    page.invite();
    fixture.detectChanges();

    const call = http.expectOne(LIST);
    expect(call.request.method).toBe('POST');
    expect(call.request.body).toEqual({
      email: 'second@nabd.test',
      displayName: 'Second Staff',
      locale: 'ar',
    });
    call.flush(
      { ...ROWS[1], userId: 'a3', email: 'second@nabd.test' },
      { status: 201, statusText: 'Created' },
    );
    http.expectOne(LIST).flush(ROWS);
    fixture.detectChanges();

    expect(page.inviting()).toBe(false);
  });

  it('edits name and locale through the staff update door', () => {
    const { fixture, http, page } = setup();

    page.openEdit(ROWS[1]);
    fixture.detectChanges();
    page.editForm.setValue({ displayName: 'Renamed Staff', locale: 'en' });
    page.saveEdit(ROWS[1]);
    fixture.detectChanges();

    const call = http.expectOne(`${LIST}/a2`);
    expect(call.request.method).toBe('PATCH');
    expect(call.request.body).toEqual({ displayName: 'Renamed Staff', locale: 'en' });
    call.flush({ ...ROWS[1], displayName: 'Renamed Staff', locale: 'en' });
    http.expectOne(LIST).flush(ROWS);
    fixture.detectChanges();

    expect(page.editing()).toBeNull();
  });
});
