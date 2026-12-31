import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {EMPTY, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {SharedCalendarLinkModel, SharedCalendarRowModel} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {ComplianceSharedCalendarLinkBarComponent} from './shared-calendar-link-bar.component';

const CODE = 'AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_abcde';
const CODE2 = 'ZyXwVuTsRqPoNmLkJiHgFeDcBa9876543210_-ABCDE';

function row(link: SharedCalendarLinkModel | null, propertyId = 11): SharedCalendarRowModel {
  return {propertyId, propertyName: 'Ejendom A', chr: null, sets: [], shownSetIds: [], link};
}

function link(code: string, expiresAt: string | null): SharedCalendarLinkModel {
  return {code, createdAt: new Date('2026-12-19T08:00:00Z'), expiresAt};
}

describe('ComplianceSharedCalendarLinkBarComponent', () => {
  let fixture: ComponentFixture<ComplianceSharedCalendarLinkBarComponent>;
  let service: {
    getSharedCalendars: ReturnType<typeof vi.fn>;
    createLink: ReturnType<typeof vi.fn>;
    withdrawLink: ReturnType<typeof vi.fn>;
  };
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let writeText: ReturnType<typeof vi.fn>;

  const el = (): HTMLElement => fixture.nativeElement;
  const button = (id: string): HTMLButtonElement => el().querySelector(`#${id}`) as HTMLButtonElement;
  const urlInput = (): HTMLInputElement | null =>
    el().querySelector('#complianceSharedCalendarLinkUrl') as HTMLInputElement | null;

  function open(): void {
    fixture = TestBed.createComponent(ComplianceSharedCalendarLinkBarComponent);
    detectChanges(fixture);
  }

  async function settle(): Promise<void> {
    await Promise.resolve();
    detectChanges(fixture);
  }

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date', 'setTimeout', 'clearTimeout']});
    vi.setSystemTime(new Date(2026, 11, 19, 10, 0));
    dialogRef = {close: vi.fn()};
    writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, 'clipboard', {value: {writeText}, configurable: true});
    service = {
      getSharedCalendars: vi.fn(() => of({success: true, message: '', model: [row(null, 7), row(null)]})),
      createLink: vi.fn(),
      withdrawLink: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceSharedCalendarLinkBarComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceSharedCalendarsService, useValue: service},
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {propertyId: 11, propertyName: 'Ejendom A'}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
  });

  it('shares with an optional Slutdato, shows the URL with the code after #, copies, renews and stops after the confirm text',
    async () => {
      service.createLink.mockReturnValueOnce(of({success: true, message: '', model: link(CODE, null)}));
      open();

      expect(service.getSharedCalendars).toHaveBeenCalledTimes(1);
      expect(urlInput()).toBeNull();
      expect(el().querySelector('label[for="complianceSharedCalendarExpiresAt"]')!.textContent!.trim())
        .toBe('Slutdato');
      expect(button('complianceSharedCalendarShareBtn').textContent!.trim()).toBe('Del med link');
      expect(el().querySelector('#complianceSharedCalendarLinkNote')!.textContent!.trim())
        .toBe('Sådan ser alle med linket kalenderen – uden login.');

      // Without a Slutdato: a link that does not expire.
      button('complianceSharedCalendarShareBtn').click();
      detectChanges(fixture);

      expect(service.createLink.mock.calls).toEqual([[11, {expiresAt: null}]]);
      expect(urlInput()!.readOnly).toBe(true);
      expect(urlInput()!.value).toBe(`${location.origin}/p/kalender#${CODE}`);
      expect(el().querySelector('#complianceSharedCalendarLinkExpires')).toBeNull();
      expect(el().querySelector('#complianceSharedCalendarShareBtn')).toBeNull();

      button('complianceSharedCalendarCopyBtn').click();
      await settle();
      expect(writeText.mock.calls).toEqual([[`${location.origin}/p/kalender#${CODE}`]]);
      expect(el().querySelector('#complianceSharedCalendarCopyLabel')!.textContent!.trim()).toBe('Kopieret');

      // "Nyt link": a new code, the old one is withdrawn by the server; "Kopieret" is reset.
      service.createLink.mockReturnValueOnce(of({success: true, message: '', model: link(CODE2, null)}));
      expect(button('complianceSharedCalendarRenewBtn').textContent!.trim()).toBe('Nyt link');
      button('complianceSharedCalendarRenewBtn').click();
      detectChanges(fixture);
      expect(service.createLink.mock.calls.at(-1)).toEqual([11, {expiresAt: null}]);
      expect(urlInput()!.value).toBe(`${location.origin}/p/kalender#${CODE2}`);
      expect(el().querySelector('#complianceSharedCalendarCopyLabel')!.textContent!.trim()).toBe('Kopiér link');

      // "Stop link" asks first; "Annuller" keeps the link.
      button('complianceSharedCalendarStopBtn').click();
      detectChanges(fixture);
      expect(el().querySelector('#complianceSharedCalendarStopConfirm')!.textContent)
        .toContain('Linket holder op med at virke med det samme.');
      expect(service.withdrawLink).not.toHaveBeenCalled();
      button('complianceSharedCalendarStopCancelBtn').click();
      detectChanges(fixture);
      expect(el().querySelector('#complianceSharedCalendarStopConfirm')).toBeNull();
      expect(urlInput()).not.toBeNull();

      button('complianceSharedCalendarStopBtn').click();
      detectChanges(fixture);
      button('complianceSharedCalendarStopConfirmBtn').click();
      detectChanges(fixture);
      expect(service.withdrawLink.mock.calls).toEqual([[11]]);
      expect(urlInput()).toBeNull();
      expect(el().querySelector('#complianceSharedCalendarStopConfirm')).toBeNull();

      // With a Slutdato: its last day is shown, and "Nyt link" keeps it.
      service.createLink.mockReturnValue(of({success: true, message: '', model: link(CODE, '2026-12-31')}));
      const expiry = el().querySelector('#complianceSharedCalendarExpiresAt') as HTMLInputElement;
      expect(expiry.type).toBe('date');
      expect(expiry.min).toBe('2026-12-19');
      expiry.value = '2026-12-31';
      button('complianceSharedCalendarShareBtn').click();
      detectChanges(fixture);
      expect(service.createLink.mock.calls.at(-1)).toEqual([11, {expiresAt: '2026-12-31'}]);
      expect(el().querySelector('#complianceSharedCalendarLinkExpires')!.textContent!.replace(/\s+/g, ' ').trim())
        .toBe('Slutdato: 31. dec. 2026');
      button('complianceSharedCalendarRenewBtn').click();
      detectChanges(fixture);
      expect(service.createLink.mock.calls.at(-1)).toEqual([11, {expiresAt: '2026-12-31'}]);
    });

  it('titles the overlay with the property and closes it with "Luk"', () => {
    open();
    expect(el().querySelector('#complianceSharedCalendarLinkTitleText')!.textContent!.replace(/\s+/g, ' ').trim())
      .toBe('Fælles kalender · Ejendom A');
    expect(el().querySelector('#complianceSharedCalendarLinkTitle mat-icon')!.getAttribute('aria-hidden')).toBe('true');
    expect(button('complianceSharedCalendarCloseBtn').textContent!.trim()).toBe('Luk');
    button('complianceSharedCalendarCloseBtn').click();
    expect(dialogRef.close).toHaveBeenCalledTimes(1);
  });

  it('shows the copy button with an aria-hidden icon beside its own label', async () => {
    service.getSharedCalendars.mockReturnValue(of({success: true, message: '', model: [row(link(CODE, null))]}));
    open();
    const icon = () => button('complianceSharedCalendarCopyBtn').querySelector('mat-icon')!;
    expect(icon().getAttribute('aria-hidden')).toBe('true');
    expect(icon().textContent!.trim()).toBe('content_copy');
    button('complianceSharedCalendarCopyBtn').click();
    await settle();
    expect(icon().textContent!.trim()).toBe('check');
    expect(el().querySelector('#complianceSharedCalendarCopyLabel')!.textContent!.trim()).toBe('Kopieret');
  });

  it('shows the live link of the property and reads an expired one as no link', () => {
    service.getSharedCalendars.mockReturnValue(of({success: true, message: '', model: [row(link(CODE, '2026-12-19'))]}));
    open();
    expect(urlInput()!.value).toBe(`${location.origin}/p/kalender#${CODE}`);
    fixture.destroy();

    service.getSharedCalendars.mockReturnValue(of({success: true, message: '', model: [row(link(CODE, '2026-12-18'))]}));
    open();
    expect(urlInput()).toBeNull();
    expect(button('complianceSharedCalendarShareBtn')).not.toBeNull();
  });

  it('shows the server\'s reason when a link call is refused, and the fallback when it gives none', () => {
    service.createLink.mockReturnValueOnce(of({success: false, message: 'Slutdatoen kan ikke ligge før i dag'}));
    open();
    button('complianceSharedCalendarShareBtn').click();
    detectChanges(fixture);
    expect(el().querySelector('#complianceSharedCalendarLinkError')!.textContent!.trim())
      .toBe('Slutdatoen kan ikke ligge før i dag');
    expect(urlInput()).toBeNull();

    service.createLink.mockReturnValueOnce(throwError(() => ''));
    button('complianceSharedCalendarShareBtn').click();
    detectChanges(fixture);
    expect(el().querySelector('#complianceSharedCalendarLinkError')!.textContent!.trim())
      .toBe('Ændringen blev ikke gemt');
  });

  it('shows the load error and no buttons when the link cannot be loaded', () => {
    service.getSharedCalendars.mockReturnValue(of({success: false, message: ''}));
    open();
    expect(el().querySelector('#complianceSharedCalendarLinkError')!.textContent!.trim())
      .toBe('Linket kunne ikke hentes');
    expect(el().querySelector('#complianceSharedCalendarShareBtn')).toBeNull();
  });

  it('turns "Kopieret" back after a few seconds, and says so when the clipboard is missing or refuses', async () => {
    service.getSharedCalendars.mockReturnValue(of({success: true, message: '', model: [row(link(CODE, null))]}));
    open();
    button('complianceSharedCalendarCopyBtn').click();
    await settle();
    expect(el().querySelector('#complianceSharedCalendarCopyLabel')!.textContent!.trim()).toBe('Kopieret');
    vi.advanceTimersByTime(3000);
    detectChanges(fixture);
    expect(el().querySelector('#complianceSharedCalendarCopyLabel')!.textContent!.trim()).toBe('Kopiér link');

    writeText.mockReturnValueOnce(Promise.reject(new Error('denied')));
    button('complianceSharedCalendarCopyBtn').click();
    await settle();
    expect(el().querySelector('#complianceSharedCalendarLinkError')!.textContent!.trim())
      .toBe('Linket kunne ikke kopieres');

    // Plain http: no clipboard at all.
    Object.defineProperty(navigator, 'clipboard', {value: undefined, configurable: true});
    button('complianceSharedCalendarCopyBtn').click();
    detectChanges(fixture);
    expect(el().querySelector('#complianceSharedCalendarLinkError')!.textContent!.trim())
      .toBe('Linket kunne ikke kopieres');
    expect(el().querySelector('#complianceSharedCalendarCopyLabel')!.textContent!.trim()).toBe('Kopiér link');
  });

  it('shows the load error and no buttons when the link call completes without an answer', () => {
    service.getSharedCalendars.mockReturnValue(EMPTY);
    open();
    expect(el().querySelector('#complianceSharedCalendarLinkError')!.textContent!.trim())
      .toBe('Linket kunne ikke hentes');
    expect(el().querySelector('#complianceSharedCalendarShareBtn')).toBeNull();
  });
});
