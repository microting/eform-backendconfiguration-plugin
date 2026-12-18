import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {parseJSON} from 'date-fns';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnWorkerTagsService} from '../../../../services';
import {ControlChange, ControlEffectiveState, ControlPlanningRowModel} from '../../models/compliance-planning.models';
import {
  COMPLIANCE_NOW,
  ComplianceStartDialogComponent,
  StartDialogData,
  localIsoDate,
} from './start-dialog.component';

const ROW: ControlPlanningRowModel = {
  linkId: 2, name: 'Gyllebeholder', placeName: 'Tank 2', rhythmText: 'Hver 3. md.', startDate: null, workerTagId: 7,
  workerTagName: 'Staldfolk', state: ControlEffectiveState.NotStarted, stateText: 'Ikke startet',
  lastChange: ControlChange.New, pendingChangeText: null, warnings: [], ownPointsCount: 0, ownPointsLinkId: null,
};

describe('ComplianceStartDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceStartDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let workerTags: {getWorkerTags: ReturnType<typeof vi.fn>};
  let now = new Date(2026, 11, 18, 12, 0);

  function setUp(data: StartDialogData): void {
    dialogRef = {close: vi.fn()};
    workerTags = {getWorkerTags: vi.fn(() => of({success: true, message: '', model: [
      {id: 7, name: 'Staldfolk', memberSiteIds: [101]},
      {id: 9, name: 'Malkere', memberSiteIds: [102, 103]},
      {id: 12, name: 'Tom gruppe', memberSiteIds: []},
    ]}))};
    TestBed.configureTestingModule({
      imports: [ComplianceStartDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: data},
        {provide: BackendConfigurationPnWorkerTagsService, useValue: workerTags},
        {provide: COMPLIANCE_NOW, useValue: () => now},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  }

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceStartDialogComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  function setDate(value: string): void {
    const input = q<HTMLInputElement>('#complianceStartDate')!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    detectChanges(fixture);
  }

  it('refuses a start date before today and says overdue dates come back after a pause on Genoptag', async () => {
    // 00:30 local on 18 December: the local date, never the UTC date of local midnight.
    now = new Date(2026, 11, 18, 0, 30);
    expect(localIsoDate(now)).toBe('2026-12-18');

    setUp({mode: 'start', propertyId: 11, rows: [ROW]});
    await render();
    expect(q<HTMLInputElement>('#complianceStartDate')!.min).toBe('2026-12-18');
    expect(q<HTMLInputElement>('#complianceStartDate')!.value).toBe('2026-12-18');

    // A browser keeps a typed date below min (the input is only invalid); jsdom drops it, so the model is set here.
    fixture.componentInstance.startDate = '2026-12-17';
    detectChanges(fixture);
    expect(text('#complianceStartDateError')).toBe('Startdatoen må ikke ligge før i dag');
    expect(q<HTMLButtonElement>('#complianceStartConfirmBtn')!.disabled).toBe(true);

    setDate('2027-01-06');
    expect(q('#complianceStartDateError')).toBeNull();
    q<HTMLButtonElement>('#complianceStartConfirmBtn')!.click();
    expect(dialogRef.close).toHaveBeenCalledWith({startDate: '2027-01-06', workerTagId: 7});
    fixture.destroy();
    TestBed.resetTestingModule();

    setUp({mode: 'resume', propertyId: 11, rows: [ROW]});
    await render();
    expect(text('#complianceResumeNotice')).toBe('Datoer i pausen kommer tilbage som overskredne');
    expect(q('#complianceStartDate')).toBeNull();
    expect(text('#complianceStartConfirmBtn')).toBe('Genoptag');
    q<HTMLButtonElement>('#complianceStartConfirmBtn')!.click();
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('offers only groups with members on the property', async () => {
    setUp({mode: 'start', propertyId: 11, rows: [ROW]});
    await render();

    expect(workerTags.getWorkerTags).toHaveBeenCalledWith(11);
    const options = Array.from(q<HTMLSelectElement>('#complianceStartGroup')!.options)
      .filter(o => !o.disabled).map(o => o.textContent!.trim());
    expect(options).toEqual(['Staldfolk', 'Malkere']);

    const group = q<HTMLSelectElement>('#complianceStartGroup')!;
    group.value = group.options[Array.from(group.options).findIndex(o => o.textContent!.trim() === 'Malkere')].value;
    group.dispatchEvent(new Event('change'));
    detectChanges(fixture);
    q<HTMLButtonElement>('#complianceStartConfirmBtn')!.click();
    expect(dialogRef.close).toHaveBeenCalledWith({startDate: expect.any(String), workerTagId: 9});
  });

  // The global `.flex-column` (styles.scss) sets `flex: 1 0 0`; on mat-dialog-content, a scrolling flex item of the
  // dialog surface, that collapses the body to 0 px (zn shard: an empty dialog). The column lives one level down.
  it('keeps flex-column off mat-dialog-content, so the body is not collapsed to 0 px', async () => {
    setUp({mode: 'start', propertyId: 11, rows: [ROW]});
    await render();
    const content = q<HTMLElement>('[mat-dialog-content]')!;
    expect(content).not.toBeNull();
    expect(content.classList.contains('flex-column')).toBe(false);
    expect(Array.from(content.children).some(child => child.classList.contains('flex-column')), 'the inner column')
      .toBe(true);
  });

  // CI run 50323450069: the host's DateInterceptor turns the row's "2027-01-06T00:00:00" into a Date (date-fns
  // parseJSON), and `startDate?.slice` threw in the constructor, so the dialog never opened.
  it('opens with a row whose start date the host\'s DateInterceptor made a Date, and keeps that date', async () => {
    now = new Date(2026, 11, 18, 12, 0);
    setUp({mode: 'start', propertyId: 11, rows: [{...ROW, startDate: parseJSON('2027-01-06T00:00:00')}]});
    await render();
    expect(q<HTMLInputElement>('#complianceStartDate')!.value).toBe('2027-01-06');
    expect(Array.from(fixture.nativeElement.querySelectorAll('#complianceStartControls li'))
      .map(li => (li as HTMLElement).textContent!.trim())).toEqual(['Gyllebeholder – Tank 2']);
  });
});
