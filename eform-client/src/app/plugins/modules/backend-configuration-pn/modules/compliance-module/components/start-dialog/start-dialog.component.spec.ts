import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlChange, ControlEffectiveState, ControlPlanningRowModel} from '../../models/compliance-planning.models';
import {ComplianceStartDialogComponent, localIsoDate} from './start-dialog.component';

const ROW: ControlPlanningRowModel = {
  linkId: 8, name: 'Pumpe', placeName: 'Tank 2', rhythmText: 'Hver 3. md.', startDate: null, workerTagId: 7,
  workerTagName: 'Staldfolk', state: ControlEffectiveState.Paused, stateText: 'Sat på pause',
  lastChange: ControlChange.Unchanged, pendingChangeText: null, warnings: [], ownPointsCount: 0, ownPointsLinkId: null,
};

describe('ComplianceStartDialogComponent ("Genoptag")', () => {
  let fixture: ComponentFixture<ComplianceStartDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};

  async function render(): Promise<void> {
    dialogRef = {close: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceStartDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {rows: [ROW]}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceStartDialogComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  it('lists the controls, says overdue dates come back after a pause, and closes with true on Genoptag', async () => {
    await render();

    expect(text('#complianceStartControls')).toBe('Pumpe – Tank 2');
    expect(text('#complianceResumeNotice')).toBe('Datoer i pausen kommer tilbage som overskredne');
    expect(text('#complianceStartConfirmBtn')).toBe('Genoptag');
    q<HTMLButtonElement>('#complianceStartConfirmBtn')!.click();
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('closes with nothing on Annuller', async () => {
    await render();

    q<HTMLButtonElement>('#complianceStartCancelBtn')!.click();
    expect(dialogRef.close).toHaveBeenCalledWith();
  });

  // The global `.flex-column` (styles.scss) sets `flex: 1 0 0`; on mat-dialog-content, a scrolling flex item of the
  // dialog surface, that collapses the body to 0 px (zn shard: an empty dialog). The column lives one level down.
  it('keeps flex-column off mat-dialog-content, so the body is not collapsed to 0 px', async () => {
    await render();
    const content = q<HTMLElement>('[mat-dialog-content]')!;
    expect(content.classList.contains('flex-column')).toBe(false);
    expect(Array.from(content.children).some(child => child.classList.contains('flex-column')), 'the inner column')
      .toBe(true);
  });

  it('localIsoDate is the local date, never the UTC date of local midnight', () => {
    expect(localIsoDate(new Date(2026, 11, 18, 0, 30))).toBe('2026-12-18');
  });
});
