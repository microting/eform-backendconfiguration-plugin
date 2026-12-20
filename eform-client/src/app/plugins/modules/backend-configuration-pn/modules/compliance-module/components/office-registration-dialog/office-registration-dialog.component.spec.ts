import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {HttpErrorResponse} from '@angular/common/http';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {parseJSON} from 'date-fns';
import {EMPTY, Subject, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  OfficeRegistrationFieldModel,
  OfficeRegistrationFormModel,
} from '../../models/compliance-office-registration.models';
import {ComplianceOfficeRegistrationService} from '../../services/compliance-office-registration.service';
import {COMPLIANCE_NOW} from '../start-dialog/start-dialog.component';
import {ComplianceOfficeRegistrationDialogComponent} from './office-registration-dialog.component';

function field(fieldId: number, fieldType: string, extra: Partial<OfficeRegistrationFieldModel> = {})
  : OfficeRegistrationFieldModel {
  return {
    fieldId, label: `Felt ${fieldId}`, description: null, fieldType, required: false, officeCanFill: fieldType !== 'Picture',
    options: [], unit: null, minValue: null, maxValue: null, decimals: null, ...extra,
  };
}

const ALL_FIELDS: OfficeRegistrationFieldModel[] = [
  field(1, 'Number', {label: 'Fyldningsgrad', required: true, unit: 'm³', decimals: 1}),
  field(2, 'SingleSelect', {label: 'Tilstand', options: [{key: '1', text: 'God'}, {key: '2', text: 'Dårlig'}]}),
  field(3, 'MultiSelect', {label: 'Fejl', options: [{key: '1', text: 'Revne'}, {key: '2', text: 'Rust'}]}),
  field(4, 'CheckBox', {label: 'Låg lukket', required: true}),
  field(5, 'Text', {label: 'Kommentar', description: 'Kort tekst'}),
  field(6, 'Date', {label: 'Tømt'}),
  field(7, 'Picture', {label: 'Foto af tanken'}),
];

function form(extra: Partial<OfficeRegistrationFormModel> = {}): OfficeRegistrationFormModel {
  return {
    complianceId: 501, propertyId: 11, propertyName: 'Ejendom A', controlName: 'Gyllebeholder – Tank 2',
    // As the interceptor delivers it: date-fns parseJSON of a zoneless date is midnight UTC.
    plannedDate: parseJSON('2026-12-06T00:00:00'),
    defaultWorkerSiteId: 102,
    workers: [{siteId: 101, name: 'Anna Andersen'}, {siteId: 102, name: 'Bo Berg'}],
    fields: [], alreadyRegistered: false, ...extra,
  };
}

describe('ComplianceOfficeRegistrationDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceOfficeRegistrationDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: {get: ReturnType<typeof vi.fn>; register: ReturnType<typeof vi.fn>};

  async function render(model: OfficeRegistrationFormModel): Promise<void> {
    dialogRef = {close: vi.fn()};
    service = {get: vi.fn(() => of({success: true, message: '', model})), register: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceOfficeRegistrationDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {complianceId: 501}},
        {provide: ComplianceOfficeRegistrationService, useValue: service},
        // 00:30 local on 20 December: "today" is the local date, never the UTC date of local midnight.
        {provide: COMPLIANCE_NOW, useValue: () => new Date(2026, 11, 20, 0, 30)},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceOfficeRegistrationDialogComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = <T extends HTMLElement>(selector: string): T[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const registerBtn = () => q<HTMLButtonElement>('#complianceOfficeRegisterBtn')!;

  /** As the user types or picks: ngModel reads a select and a checkbox on "change", the rest on "input". */
  async function set(selector: string, value: string | boolean): Promise<void> {
    const el = q<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>(selector)!;
    if (typeof value === 'boolean') {
      (el as HTMLInputElement).checked = value;
    } else {
      el.value = value;
    }
    const isChange = el instanceof HTMLSelectElement || (el as HTMLInputElement).type === 'checkbox';
    el.dispatchEvent(new Event(isChange ? 'change' : 'input'));
    await settle();
  }

  it('shows property, control and planned date, pre-selects the default worker, and refuses a done date after today',
    async () => {
      await render(form());

      expect(service.get).toHaveBeenCalledWith(501);
      expect(text('#complianceOfficeTitle')).toBe('Udfør fra kontoret');
      expect(text('#complianceOfficeProperty')).toBe('Ejendom A');
      expect(text('#complianceOfficeControl')).toBe('Gyllebeholder – Tank 2');
      expect(text('#complianceOfficePlanned')).toBe('06-12-2026');

      expect(text('label[for="complianceOfficeWorker"]')).toBe('Udført af *');
      expect(all('#complianceOfficeWorker option').map(o => o.textContent!.trim()))
        .toEqual(['Anna Andersen', 'Bo Berg']);
      const worker = q<HTMLSelectElement>('#complianceOfficeWorker')!;
      expect(worker.options[worker.selectedIndex].textContent!.trim()).toBe('Bo Berg');

      expect(text('label[for="complianceOfficeDoneDate"]')).toBe('Udført dato *');
      const doneDate = q<HTMLInputElement>('#complianceOfficeDoneDate')!;
      expect(doneDate.value).toBe('2026-12-20');
      expect(doneDate.max).toBe('2026-12-20');
      expect(text('label[for="complianceOfficeNote"]')).toBe('Note (valgfri)');
      expect(text('#complianceOfficeNotice')).toBe(
        'Registreres som udført af den valgte medarbejder på den valgte dato. Eksterne rapporter viser kun medarbejderens initialer.');
      expect(text('#complianceOfficeCancelBtn')).toBe('Annuller');
      expect(text('#complianceOfficeRegisterBtn')).toBe('Registrer');
      expect(registerBtn().disabled).toBe(false);

      await set('#complianceOfficeDoneDate', '2026-12-21');
      expect(registerBtn().disabled).toBe(true);
      await set('#complianceOfficeDoneDate', '');
      expect(registerBtn().disabled).toBe(true);
      await set('#complianceOfficeDoneDate', '2026-12-19');
      expect(registerBtn().disabled).toBe(false);

      q<HTMLButtonElement>('#complianceOfficeCancelBtn')!.click();
      expect(dialogRef.close).toHaveBeenCalledWith();
      expect(service.register).not.toHaveBeenCalled();
    });

  it('says the round is already registered and offers no registration', async () => {
    await render(form({alreadyRegistered: true, fields: ALL_FIELDS}));

    expect(text('#complianceOfficeAlreadyRegistered')).toBe('Runden er allerede registreret');
    expect(q('#complianceOfficeWorker')).toBeNull();
    expect(q('#complianceOfficeRegisterBtn')).toBeNull();
  });

  it('renders Number with unit and decimals, selects, CheckBox, Text, Date, and Picture as an app-only note; blocks Registrer while a required field is empty',
    async () => {
      await render(form({fields: ALL_FIELDS}));

      expect(all('[data-field-id]').map(el => el.getAttribute('data-field-type')))
        .toEqual(['Number', 'SingleSelect', 'MultiSelect', 'CheckBox', 'Text', 'Date', 'Picture']);

      expect(text('#complianceOfficeLabel-1')).toBe('Fyldningsgrad *');
      const number = q<HTMLInputElement>('#complianceOfficeValue-1')!;
      expect(number.getAttribute('inputmode')).toBe('decimal');
      expect(number.placeholder).toBe('0,0');
      expect(text('#complianceOfficeUnit-1')).toBe('m³');

      expect(all('#complianceOfficeValue-2 option').map(o => o.textContent!.trim())).toEqual(['', 'God', 'Dårlig']);
      expect(all('[data-field-id="3"] input[type="checkbox"][data-option]').length).toBe(2);
      expect(text('[data-field-id="3"]')).toContain('Revne');
      expect(q<HTMLInputElement>('#complianceOfficeValue-4')!.type).toBe('checkbox');
      expect(text('#complianceOfficeLabel-4')).toBe('Låg lukket *');
      expect(q<HTMLInputElement>('#complianceOfficeValue-5')!.type).toBe('text');
      expect(text('[data-field-id="5"]')).toContain('Kort tekst');
      expect(q<HTMLInputElement>('#complianceOfficeValue-6')!.type).toBe('date');
      expect(q('#complianceOfficeValue-7')).toBeNull();
      expect(text('#complianceOfficeAppOnly-7')).toBe('Billeder kan kun tages i appen');

      // Both required fields are empty.
      expect(registerBtn().disabled).toBe(true);
      await set('#complianceOfficeValue-1', 'abc');
      expect(text('#complianceOfficeNumberError-1')).toBe('Angiv et tal');
      expect(registerBtn().disabled).toBe(true);
      await set('#complianceOfficeValue-1', '2,5');
      expect(q('#complianceOfficeNumberError-1')).toBeNull();
      expect(registerBtn().disabled).toBe(true);
      await set('#complianceOfficeValue-4', true);
      expect(registerBtn().disabled).toBe(false);
      await set('#complianceOfficeValue-4', false);
      expect(registerBtn().disabled).toBe(true);
    });

  it('requires a note when Afvigelse is on, posts once (button disabled in flight), and reports follow-up ids and warnings',
    async () => {
      // Field 8: an unticked, optional CheckBox still sends "unchecked".
      await render(form({fields: [ALL_FIELDS[0], ALL_FIELDS[2], ALL_FIELDS[3], ALL_FIELDS[6],
        field(8, 'CheckBox', {label: 'Lugt'})]}));
      await set('#complianceOfficeValue-1', '2,5');
      q<HTMLInputElement>('#complianceOfficeValue-3-2')!.click();
      q<HTMLInputElement>('#complianceOfficeValue-3-1')!.click();
      await settle();
      await set('#complianceOfficeValue-4', true);
      expect(registerBtn().disabled).toBe(false);

      // "Afvigelse" on the Picture field: a note is required.
      expect(q('#complianceOfficeDeviation-7')!.closest('label')!.textContent!.trim()).toBe('Afvigelse');
      await set('#complianceOfficeDeviation-7', true);
      const deviationNote = q<HTMLTextAreaElement>('#complianceOfficeDeviationNote-7')!;
      expect(deviationNote.placeholder).toBe('Beskriv afvigelsen – der oprettes en opfølgning i Adhoc');
      expect(registerBtn().disabled).toBe(true);
      await set('#complianceOfficeDeviationNote-7', '   ');
      expect(registerBtn().disabled).toBe(true);
      await set('#complianceOfficeDeviationNote-7', 'Revne i låget');
      expect(registerBtn().disabled).toBe(false);
      await set('#complianceOfficeNote', ' Ringet op ');

      // Busy (409): the server's text, the dialog stays open, and Registrer can be pressed again. In the running app
      // the host's HttpErrorInterceptor normally swallows a 409 (it retries, then completes without a value; see the
      // EMPTY spec below), so this covers the component's own path for a 409 that does reach it.
      service.register.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
        status: 409, error: {success: false, message: 'Runden behandles lige nu – prøv igen'},
      })));
      registerBtn().click();
      await settle();
      expect(text('#complianceOfficeError')).toBe('Runden behandles lige nu – prøv igen');
      expect(dialogRef.close).not.toHaveBeenCalled();
      expect(registerBtn().disabled).toBe(false);

      const answer = new Subject<unknown>();
      service.register.mockReturnValue(answer);
      registerBtn().click();
      await settle();
      expect(registerBtn().disabled).toBe(true);
      registerBtn().click();
      expect(service.register).toHaveBeenCalledTimes(2);
      expect(service.register).toHaveBeenLastCalledWith(501, {
        siteId: 102,
        doneDate: '2026-12-20',
        note: 'Ringet op',
        answers: [
          {fieldId: 1, value: '2,5', deviation: false, deviationNote: null},
          {fieldId: 3, value: '1|2', deviation: false, deviationNote: null},
          {fieldId: 4, value: 'checked', deviation: false, deviationNote: null},
          {fieldId: 7, value: null, deviation: true, deviationNote: 'Revne i låget'},
          {fieldId: 8, value: 'unchecked', deviation: false, deviationNote: null},
        ],
      });
      expect(q('#complianceOfficeError')).toBeNull();

      const result = {
        caseId: 9001, followUpTaskIds: [41], alreadyRegistered: false,
        warnings: ['Opfølgningen kunne ikke oprettes – den oprettes ved næste forsøg'],
      };
      answer.next({success: true, message: '', model: result});
      answer.complete();
      expect(dialogRef.close).toHaveBeenCalledWith(result);
    });

  it('shows the load error when the form never arrives (the host interceptor completes without a value)', async () => {
    await render(form());
    fixture.destroy();
    service.get.mockReturnValue(EMPTY);
    fixture = TestBed.createComponent(ComplianceOfficeRegistrationDialogComponent);
    await settle();

    expect(text('#complianceOfficeError')).toBe('Runden kunne ikke hentes');
    expect(q('#complianceOfficeWorker')).toBeNull();
    expect(text('#complianceOfficeCancelBtn')).toBe('Annuller');
  });

  it('enables Registrer again and shows the generic error when the POST completes without a value', async () => {
    await render(form());
    service.register.mockReturnValue(EMPTY);

    registerBtn().click();
    await settle();

    expect(service.register).toHaveBeenCalledTimes(1);
    expect(text('#complianceOfficeError')).toBe('Ændringen blev ikke gemt');
    expect(registerBtn().disabled).toBe(false);
    expect(dialogRef.close).not.toHaveBeenCalled();
  });
});
