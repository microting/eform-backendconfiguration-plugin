import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {WorkerCoverageModel, WorkerListRow} from '../../../models/compliance-workers.models';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerDialogComponent, WorkerDialogData} from './worker-dialog.component';
import {WORKER_DIALOG_DATE_PROVIDERS} from './worker-dialog.testing';

const ROW = {
  siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: null, roleName: null,
  phone: '12345678', email: 'mette@example.com', timeRegistrationEnabled: true, tags: [{id: 7, name: 'Stald'}],
  properties: [{id: 3, name: 'Hedegård', city: 'Vejen'}], functionsOn: 3, functionsTotal: 6, languageCode: 'da',
  hireDate: '2026-03-01', hireDateMissing: false, referencePeriodMonths: 12,
} as WorkerListRow;
const COVERAGE: WorkerCoverageModel = {
  gaps: [{propertyId: 3, propertyName: 'Hedegård', tagId: 7, tagName: 'Stald', kind: 'required', openCount: 0, rollouts: 1}],
  candidates: [{siteId: 11, name: 'Anna Berg', propertyIds: []}],
};

/** R10: Redigér taking a group off its last member shows "Vælg, hvem der overtager" and saves again. */
describe('ComplianceWorkerDialogComponent takeover', () => {
  let fixture: ComponentFixture<ComplianceWorkerDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: {create: ReturnType<typeof vi.fn>; update: ReturnType<typeof vi.fn>};

  async function render(): Promise<void> {
    dialogRef = {close: vi.fn()};
    service = {
      create: vi.fn(),
      update: vi.fn()
        .mockReturnValueOnce(of({success: false, message: '', model: {siteId: 42, warnings: [], coverage: COVERAGE}}))
        .mockReturnValue(of({success: true, message: '', model: {siteId: 42, initials: 'MLU', warnings: []}})),
    };
    const data: WorkerDialogData = {
      row: ROW,
      roles: [],
      tags: [{id: 7, name: 'Stald'}] as any,
      properties: [{id: 3, name: 'Hedegård'}] as any,
      languages: [{languageCode: 'da', name: 'Danish'}],
    };
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerDialogComponent, TranslateModule.forRoot()],
      providers: [
        ...WORKER_DIALOG_DATE_PROVIDERS,
        {provide: MatDialogRef, useValue: dialogRef},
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

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);

  async function click(selector: string): Promise<void> {
    q<HTMLElement>(selector)!.click();
    await settle();
  }

  it('shows the gap with "bruges i en udrulning", then saves with the takeover', async () => {
    await render();
    await click('#complianceWorkerTag-7');

    await click('#complianceWorkerSaveBtn');

    expect(q('#complianceWorkerDialog')).toBeNull();
    expect(q('.complianceWorkerTakeoverGap label')!.textContent!.trim().replace(/\s+/g, ' '))
      .toBe('Stald på Hedegård · bruges i en udrulning');
    expect(q('#complianceWorkerTakeoverSaveBtn')!.textContent!.trim()).toBe('Overtag og gem');

    const select = q<HTMLSelectElement>('#complianceWorkerTakeoverSelect-3-7')!;
    select.selectedIndex = 1;
    select.dispatchEvent(new Event('change'));
    await settle();
    await click('#complianceWorkerTakeoverSaveBtn');

    expect(service.update).toHaveBeenLastCalledWith(42, expect.objectContaining({
      tagIds: [], takeovers: [{propertyId: 3, tagId: 7, successorSiteId: 11}], skipMiljoeteam: false,
    }));
    expect(dialogRef.close).toHaveBeenCalledWith(expect.objectContaining({saved: expect.objectContaining({siteId: 42})}));
  });
});
