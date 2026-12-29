import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {WorkerListRow} from '../../../models/compliance-workers.models';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerDialogComponent, WorkerDialogData} from './worker-dialog.component';
import {WORKER_DIALOG_DATE_PROVIDERS} from './worker-dialog.testing';

const ROLES = [
  {id: 1, key: 'leader', name: 'Leder', sortOrder: 1, isLeader: true},
  {id: 2, key: 'employee', name: 'Medarbejder', sortOrder: 2, isLeader: false},
];

function row(extra: Partial<WorkerListRow> = {}): WorkerListRow {
  return {
    siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 1, roleName: 'Leder',
    phone: '12345678', email: 'mette@example.com', timeRegistrationEnabled: true, tags: [{id: 7, name: 'Stald'}],
    properties: [{id: 3, name: 'Hedegård', city: 'Vejen'}], functionsOn: 3, functionsTotal: 6, languageCode: 'en-US',
    hireDate: '2026-03-01', hireDateMissing: false, referencePeriodMonths: 12, ...extra,
  };
}

describe('ComplianceWorkerDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceWorkerDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: {create: ReturnType<typeof vi.fn>; update: ReturnType<typeof vi.fn>};
  let toastr: {warning: ReturnType<typeof vi.fn>};

  async function render(worker: WorkerListRow | null): Promise<void> {
    dialogRef = {close: vi.fn()};
    toastr = {warning: vi.fn()};
    service = {
      create: vi.fn(() => of({success: true, message: '', model: {siteId: 50, initials: 'ABE', warnings: ['Bemærk']}})),
      update: vi.fn(() => of({success: true, message: '', model: {siteId: 42, initials: 'MLU', warnings: []}})),
    };
    const data: WorkerDialogData = {
      row: worker,
      roles: ROLES,
      tags: [{id: 7, name: 'Stald'}, {id: 8, name: 'Mark'}] as any,
      properties: [{id: 3, name: 'Hedegård'}, {id: 4, name: 'Bakkegård'}] as any,
      languages: [{languageCode: 'da', name: 'Danish'}, {languageCode: 'en-US', name: 'English'}],
    };
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerDialogComponent, TranslateModule.forRoot()],
      providers: [
        ...WORKER_DIALOG_DATE_PROVIDERS,
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: data},
        {provide: ComplianceWorkersService, useValue: service},
        {provide: ToastrService, useValue: toastr},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerDialogComponent);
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
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const saveBtn = () => q<HTMLButtonElement>('#complianceWorkerSaveBtn')!;

  async function set(selector: string, value: string | boolean): Promise<void> {
    const el = q<HTMLInputElement | HTMLSelectElement>(selector)!;
    if (typeof value === 'boolean') {
      (el as HTMLInputElement).checked = value;
    } else {
      el.value = value;
    }
    const isChange = el instanceof HTMLSelectElement || (el as HTMLInputElement).type === 'checkbox';
    el.dispatchEvent(new Event(isChange ? 'change' : 'input'));
    await settle();
  }

  it('Opret requires names, mobile, hire date and a property; it defaults to Medarbejder and notes a missing group',
    async () => {
      await render(null);

      expect(text('#complianceWorkerDialogTitle')).toBe('Opret medarbejder');
      expect(text('label[for="complianceWorkerHireDate"]')).toBe('Ansættelsesdato *');
      expect(text('label[for="complianceWorkerPhone"]')).toBe('Mobilnummer *');
      const role = q<HTMLSelectElement>('#complianceWorkerRole')!;
      expect(role.options[role.selectedIndex].textContent!.trim()).toBe('Medarbejder');
      expect(text('#complianceWorkerNoGroupNote')).toBe(
        'Medarbejderen er ikke i en gruppe og får derfor ingen opgaver i Adhoc og Kontroller. Du kan godt gemme.');
      expect(q('#complianceWorkerResignBtn')).toBeNull();
      expect(saveBtn().disabled).toBe(true);

      await set('#complianceWorkerFirstName', 'Anna');
      await set('#complianceWorkerLastName', 'Berg');
      await set('#complianceWorkerPhone', '87654321');
      await set('#complianceWorkerProperty-4', true);
      expect(saveBtn().disabled, 'still no hire date').toBe(true);
      await set('#complianceWorkerHireDate', '01-12-2026');
      expect(saveBtn().disabled).toBe(false);

      await set('#complianceWorkerTag-8', true);
      expect(q('#complianceWorkerNoGroupNote')).toBeNull();
      await set('#complianceWorkerPeriod', '1: 4');

      saveBtn().click();
      await settle();
      expect(service.create).toHaveBeenCalledWith({
        firstName: 'Anna', lastName: 'Berg', employeeNo: '', phoneNumber: '87654321', email: '', languageCode: 'da',
        roleId: 2, hireDate: '2026-12-01', referencePeriodMonths: 4, propertyIds: [4], tagIds: [8],
      });
      expect(toastr.warning).toHaveBeenCalledWith('Bemærk');
      expect(dialogRef.close).toHaveBeenCalledWith({saved: {siteId: 50, initials: 'ABE', warnings: ['Bemærk']}});
    });

  it('Redigér fills the row, needs no hire date, warns when it is missing, and saves with PUT', async () => {
    await render(row({hireDate: null, hireDateMissing: true, phone: ''}));

    expect(text('#complianceWorkerDialogTitle')).toBe('Redigér Mette Lund');
    expect(text('#complianceWorkerAvatar')).toBe('MLU');
    expect(text('#complianceWorkerAvatarNote')).toBe('Uden billede vises initialerne MLU');
    expect(text('#complianceWorkerHireDateMissing')).toBe('Ansættelsesdato mangler');
    expect(text('label[for="complianceWorkerHireDate"]')).toBe('Ansættelsesdato');
    expect(q<HTMLInputElement>('#complianceWorkerFirstName')!.value).toBe('Mette');
    expect(q<HTMLInputElement>('#complianceWorkerTag-7')!.checked).toBe(true);
    expect(q<HTMLInputElement>('#complianceWorkerProperty-3')!.checked).toBe(true);
    expect(saveBtn().disabled).toBe(false);

    await set('#complianceWorkerEmployeeNo', '2000');
    saveBtn().click();
    await settle();
    expect(service.update).toHaveBeenCalledWith(42, expect.objectContaining({
      firstName: 'Mette', employeeNo: '2000', hireDate: null, roleId: 1, referencePeriodMonths: 12,
      languageCode: 'en-US', propertyIds: [3], tagIds: [7],
    }));
    expect(dialogRef.close).toHaveBeenCalledWith({saved: {siteId: 42, initials: 'MLU', warnings: []}});
  });

  it('Redigér refuses to save without a property, and "Ophør medarbejder" asks the page to resign', async () => {
    await render(row());
    expect(q('#complianceWorkerHireDateMissing')).toBeNull();

    await set('#complianceWorkerProperty-3', false);
    expect(saveBtn().disabled).toBe(true);
    expect(text('#complianceWorkerPropertyRequired')).toBe('Vælg mindst én ejendom');

    q<HTMLButtonElement>('#complianceWorkerResignBtn')!.click();
    expect(dialogRef.close).toHaveBeenCalledWith({resign: true});
  });

  it('keeps the dialog open with the server\'s reason on a refusal', async () => {
    await render(row());
    service.update.mockReturnValue(of({success: false, message: 'Lønnummeret bruges af en anden medarbejder'}));

    saveBtn().click();
    await settle();
    expect(text('#complianceWorkerDialogError')).toBe('Lønnummeret bruges af en anden medarbejder');
    expect(dialogRef.close).not.toHaveBeenCalled();
  });
});
