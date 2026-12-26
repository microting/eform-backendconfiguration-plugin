import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ApproveTransferData,
  ApproveTransferOutcome,
  ComplianceApproveTransferDialogComponent,
} from './approve-transfer-dialog.component';

const OUTCOME: ApproveTransferOutcome = {
  summary: {key: 'Compliance area matrix: Transferred to the properties: {{added}} added, {{closed}} closed.',
    params: {added: 2, closed: 0}},
  refused: [{title: 'Hedegård', label: 'Vaskerum', message: 'Området har aktive kontroller (Vaskerum)'}],
  notes: ['Slagtesvin · Bakkegården: Halebid er ikke slået til'],
};

describe('ComplianceApproveTransferDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceApproveTransferDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>; disableClose: boolean};
  let data: ApproveTransferData;

  function render(apply: ApproveTransferData['apply']): void {
    data = {
      title: 'Compliance area matrix: Approve and transfer to the properties',
      lead: 'Compliance area matrix: The following is transferred to the properties. Closed areas leave the pickers, but data and history are kept.',
      groups: [{title: 'Hedegård', items: [{label: 'Slagtesvin', change: 'add', count: 2},
        {label: 'Vaskerum', change: 'remove', count: 1}]}],
      apply,
    };
    TestBed.configureTestingModule({
      imports: [ComplianceApproveTransferDialogComponent, TranslateModule.forRoot()],
      providers: [{provide: MatDialogRef, useValue: dialogRef}, {provide: MAT_DIALOG_DATA, useValue: data}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceApproveTransferDialogComponent);
    detectChanges(fixture);
  }

  beforeEach(() => {
    dialogRef = {close: vi.fn(), disableClose: false};
  });

  afterEach(() => fixture?.destroy());

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (selector: string) => (el().querySelector(selector) as HTMLElement | null)?.textContent
    ?.replace(/\s+/g, ' ').trim() ?? null;
  const click = (selector: string) => {
    (el().querySelector(selector) as HTMLButtonElement).click();
    detectChanges(fixture);
  };

  it('lists the diff per row, and goes back to the draft without applying', () => {
    const apply = vi.fn(() => of(OUTCOME));
    render(apply);
    expect(text('#complianceApproveTransferTitle')).toBe('Godkend og overfør til ejendommene');
    expect(text('.approve-transfer-group-title')).toBe('Hedegård');
    expect(text('.approve-transfer-group > span')).toBe('+ Slagtesvin ×2 · − Vaskerum');
    click('#complianceApproveTransferBack');
    expect(apply).not.toHaveBeenCalled();
    expect(dialogRef.close).toHaveBeenCalledWith(false);
  });

  it('applies once, then shows the summary, the refused lines and the notes, and closes with true', () => {
    const answer = new Subject<ApproveTransferOutcome>();
    const apply = vi.fn(() => answer);
    render(apply);
    click('#complianceApproveTransferApprove');
    expect((el().querySelector('#complianceApproveTransferApprove') as HTMLButtonElement).disabled).toBe(true);
    expect(dialogRef.disableClose).toBe(true);
    fixture.componentInstance.approve();
    expect(apply).toHaveBeenCalledTimes(1);

    answer.next(OUTCOME);
    answer.complete();
    detectChanges(fixture);
    expect(text('#complianceApproveTransferSummary')).toBe('Overført til ejendommene: 2 tilføjet, 0 afsluttet.');
    expect(text('.approve-transfer-refused')).toBe('Vaskerum på Hedegård: Området har aktive kontroller (Vaskerum)');
    expect(text('.approve-transfer-note')).toBe('Slagtesvin · Bakkegården: Halebid er ikke slået til');
    click('#complianceApproveTransferClose');
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('shows a failed apply and lets the user try again', () => {
    const apply = vi.fn().mockReturnValueOnce(throwError(() => ({success: false, message: ''})))
      .mockReturnValueOnce(of(OUTCOME));
    render(apply);
    click('#complianceApproveTransferApprove');
    expect(text('#complianceApproveTransferError')).toBe('Ændringerne kunne ikke overføres');
    expect(dialogRef.disableClose).toBe(false);
    click('#complianceApproveTransferApprove');
    expect(text('#complianceApproveTransferSummary')).toBe('Overført til ejendommene: 2 tilføjet, 0 afsluttet.');
  });
});
