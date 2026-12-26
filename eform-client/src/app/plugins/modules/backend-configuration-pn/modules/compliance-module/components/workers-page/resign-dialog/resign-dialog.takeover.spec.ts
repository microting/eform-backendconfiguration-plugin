import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {WorkerCoverageModel, WorkerListRow} from '../../../models/compliance-workers.models';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {COMPLIANCE_NOW} from '../../start-dialog/start-dialog.component';
import {ComplianceWorkerResignDialogComponent} from './resign-dialog.component';

const ROW = {siteId: 42, firstName: 'Mette', lastName: 'Lund'} as WorkerListRow;
const COVERAGE: WorkerCoverageModel = {
  gaps: [{
    propertyId: 1, propertyName: 'Bakkevej 14', tagId: 7, tagName: 'Foder', kind: 'required', openCount: 3, rollouts: 0,
  }],
  candidates: [{siteId: 11, name: 'Anna Berg', propertyIds: [1]}],
};

/** R10: Ophør of the last member of a group with tasks shows "Vælg, hvem der overtager" and resigns again. */
describe('ComplianceWorkerResignDialogComponent takeover', () => {
  let fixture: ComponentFixture<ComplianceWorkerResignDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: {resign: ReturnType<typeof vi.fn>};

  async function render(): Promise<void> {
    dialogRef = {close: vi.fn()};
    service = {
      resign: vi.fn()
        .mockReturnValueOnce(of({success: false, message: '', model: {coverage: COVERAGE}}))
        .mockReturnValue(of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerResignDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {row: ROW}},
        {provide: ComplianceWorkersService, useValue: service},
        {provide: COMPLIANCE_NOW, useValue: () => new Date(2026, 11, 20, 12, 0)},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerResignDialogComponent);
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
    q<HTMLButtonElement>(selector)!.click();
    await settle();
  }

  async function chooseAnna(): Promise<void> {
    const select = q<HTMLSelectElement>('#complianceWorkerTakeoverSelect-1-7')!;
    select.selectedIndex = 1;
    select.dispatchEvent(new Event('change'));
    await settle();
  }

  it('shows the takeover step in place of the form, then resigns with the takeover', async () => {
    await render();

    await click('#complianceWorkerResignSaveBtn');

    expect(q('#complianceWorkerResignDialog')).toBeNull();
    expect(q('#complianceWorkerTakeover')).not.toBeNull();
    expect(q('#complianceWorkerResignError')).toBeNull();
    expect(dialogRef.close).not.toHaveBeenCalled();

    await chooseAnna();
    await click('#complianceWorkerTakeoverSaveBtn');

    expect(service.resign).toHaveBeenLastCalledWith(42, {
      resignedAt: '2026-12-20', reason: null, reasonText: null,
      takeovers: [{propertyId: 1, tagId: 7, successorSiteId: 11}], skipMiljoeteam: false,
    });
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('Tilbage returns to the form and keeps the choice for the next step', async () => {
    await render();
    await click('#complianceWorkerResignSaveBtn');
    await chooseAnna();

    await click('#complianceWorkerTakeoverBackBtn');
    expect(q('#complianceWorkerResignDialog')).not.toBeNull();

    service.resign.mockReturnValueOnce(of({success: false, message: '', model: {coverage: COVERAGE}}));
    await click('#complianceWorkerResignSaveBtn');

    expect(q<HTMLButtonElement>('#complianceWorkerTakeoverSaveBtn')!.disabled).toBe(false);
  });

  it('a refusal of the second call goes back to the form with the reason', async () => {
    await render();
    await click('#complianceWorkerResignSaveBtn');
    await chooseAnna();
    service.resign.mockReturnValueOnce(of({success: false, message: 'Medarbejderen er stadig tildelt.'}));

    await click('#complianceWorkerTakeoverSaveBtn');

    expect(q('#complianceWorkerTakeover')).toBeNull();
    expect(q('#complianceWorkerResignError')!.textContent!.trim()).toBe('Medarbejderen er stadig tildelt.');
  });
});
