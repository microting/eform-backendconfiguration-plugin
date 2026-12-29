import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {RoleChangePreviewModel} from '../../../models/compliance-role-rights.models';
import {WorkerListRow} from '../../../models/compliance-workers.models';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerDialogComponent, WorkerDialogData} from './worker-dialog.component';
import {WORKER_DIALOG_DATE_PROVIDERS} from './worker-dialog.testing';

const ROLES = [
  {id: 1, key: 'owner', name: 'Ejer', sortOrder: 1, isLeader: true},
  {id: 5, key: 'employee', name: 'Medarbejder', sortOrder: 5, isLeader: false},
];

const ROW: WorkerListRow = {
  siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 5,
  roleName: 'Medarbejder', phone: '12345678', email: 'mette@example.com', timeRegistrationEnabled: true,
  tags: [{id: 7, name: 'Stald'}], properties: [{id: 3, name: 'Hedegård', city: 'Vejen'}], functionsOn: 3,
  functionsTotal: 6, languageCode: 'da', hireDate: '2026-03-01', hireDateMissing: false, referencePeriodMonths: 12,
};

/** R17b in Redigér: changing the role says which functions follow the new role's standard on save. */
describe('ComplianceWorkerDialogComponent, role standards (R17b)', () => {
  let fixture: ComponentFixture<ComplianceWorkerDialogComponent>;
  let service: {create: ReturnType<typeof vi.fn>; update: ReturnType<typeof vi.fn>; roleChange: ReturnType<typeof vi.fn>};

  async function render(row: WorkerListRow | null, preview: RoleChangePreviewModel): Promise<void> {
    service = {
      create: vi.fn(),
      update: vi.fn(),
      roleChange: vi.fn(() => of({success: true, message: '', model: preview})),
    };
    const data: WorkerDialogData = {
      row, roles: ROLES, tags: [{id: 7, name: 'Stald'}] as any, properties: [{id: 3, name: 'Hedegård'}] as any,
      languages: [{languageCode: 'da', name: 'Danish'}],
    };
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerDialogComponent, TranslateModule.forRoot()],
      providers: [
        ...WORKER_DIALOG_DATE_PROVIDERS,
        {provide: MatDialogRef, useValue: {close: vi.fn()}},
        {provide: MAT_DIALOG_DATA, useValue: data},
        {provide: ComplianceWorkersService, useValue: service},
        {provide: ToastrService, useValue: {warning: vi.fn()}},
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

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  async function chooseRole(label: string): Promise<void> {
    const select = q<HTMLSelectElement>('#complianceWorkerRole')!;
    select.selectedIndex = Array.from(select.options).findIndex(o => o.textContent!.trim() === label);
    select.dispatchEvent(new Event('change'));
    await settle();
  }

  it('Redigér: a new role asks the server and names the functions that change, and the refused ones', async () => {
    await render(ROW, {
      changes: [{siteId: 42, fn: 'chemical', value: true}],
      refused: [{fn: 'archive', message: 'Arkiv kræver et login'}],
    });
    expect(q('#complianceWorkerRoleChange')).toBeNull();

    await chooseRole('Ejer');

    expect(service.roleChange).toHaveBeenCalledWith(42, 1);
    expect(text('#complianceWorkerRoleChange')).toBe('Ved Gem følger funktionerne den nye rolle: + Kemi');
    expect(text('.worker-role-change-refused')).toBe('Arkiv forbliver som nu: Arkiv kræver et login');
  });

  it('Redigér: nothing to change (or the switch off) shows nothing', async () => {
    await render(ROW, {changes: [], refused: []});
    await chooseRole('Ejer');
    expect(service.roleChange).toHaveBeenCalledTimes(1);
    expect(q('#complianceWorkerRoleChange')).toBeNull();
    expect(q('.worker-role-change-refused')).toBeNull();
  });

  it('Opret does not ask: a new worker has no functions to change yet', async () => {
    await render(null, {changes: [{siteId: 0, fn: 'adhoc', value: true}], refused: []});
    await chooseRole('Ejer');
    expect(service.roleChange).not.toHaveBeenCalled();
    expect(q('#complianceWorkerRoleChange')).toBeNull();
  });
});
