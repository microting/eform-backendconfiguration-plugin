import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {
  BackendConfigurationPnPropertiesService,
  BackendConfigurationPnWorkerTagsService,
} from '../../../../services';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlRolloutModel} from '../../models/compliance-rollouts.models';
import {ComplianceRolloutsService} from '../../services/compliance-rollouts.service';
import {ComplianceRolloutDialogComponent} from './rollout-dialog.component';

const PROPERTIES = [{id: 1, name: 'Hovedgården'}, {id: 2, name: 'Nørremark'}, {id: 3, name: 'Søndergård'}];
const GROUPS = [{id: 5, name: 'Staldfolk'}, {id: 6, name: 'Mark'}];
/** Per group, the properties it has no live member on. */
const NO_MEMBERS: Record<number, number[]> = {5: [2, 3], 6: []};

describe('ComplianceRolloutDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceRolloutDialogComponent>;
  let rollouts: Record<string, ReturnType<typeof vi.fn>>;
  let dialogRef: {close: ReturnType<typeof vi.fn>; disableClose: boolean};

  beforeEach(() => {
    // Wednesday 16 December 2026, late evening: the UTC date may already be the 17th.
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 16, 23, 30));
    rollouts = {
      getRollouts: vi.fn(() => of({success: true, message: '', model: []})),
      getRollout: vi.fn(),
      createRollout: vi.fn(() => of({success: true, message: '', model: 40})),
      updateRollout: vi.fn(() => of({success: true, message: ''})),
      checkGroup: vi.fn((group: number, ids: number[]) =>
        of({success: true, message: '', model: ids.filter(id => NO_MEMBERS[group].includes(id))})),
      preview: vi.fn(() => of({success: true, message: '', model: []})),
      startRun: vi.fn(() => of({success: true, message: '', model: {
        runId: 70, runNumber: 1, propertyIds: [1, 2], startedAt: '', finishedAt: null,
        new: 0, changed: 0, unchanged: 0, leftOut: 0, failed: 0}})),
      runProperty: vi.fn(() => of({success: true, message: '', model: {
        new: 1, changed: 0, unchanged: 0, leftOut: 0, skipped: 0, failed: 0, messages: []}})),
    };
    dialogRef = {close: vi.fn(), disableClose: false};
    TestBed.configureTestingModule({
      imports: [ComplianceRolloutDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MAT_DIALOG_DATA, useValue: {setId: 9, setName: 'Miljøtilsyn'}},
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: ComplianceRolloutsService, useValue: rollouts},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: PROPERTIES}))}},
        {provide: BackendConfigurationPnWorkerTagsService, useValue: {
          getWorkerTags: vi.fn(() => of({success: true, message: '', model: GROUPS}))}},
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

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceRolloutDialogComponent);
    await refresh();
  }

  async function refresh(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.trim().replace(/\s+/g, ' ');

  async function input(selector: string, value: string): Promise<void> {
    const element = q<HTMLInputElement>(selector)!;
    element.value = value;
    element.dispatchEvent(new Event('input'));
    await refresh();
  }

  async function choose(selector: string, label: string): Promise<void> {
    const select = q<HTMLSelectElement>(selector)!;
    select.value = Array.from(select.options).find(o => o.textContent!.trim() === label)!.value;
    select.dispatchEvent(new Event('change'));
    await refresh();
  }

  async function check(propertyId: number, checked = true): Promise<void> {
    const box = q<HTMLInputElement>(`#complianceRolloutPropertyCheck-${propertyId}`)!;
    box.checked = checked;
    box.dispatchEvent(new Event('change'));
    await refresh();
  }

  async function click(selector: string): Promise<void> {
    q<HTMLButtonElement>(selector)!.click();
    await refresh();
  }

  const runDisabled = (): boolean => q<HTMLButtonElement>('#complianceRolloutRunBtn')!.disabled;

  it('defaults the start date to next Monday and refuses a date before today', async () => {
    await render();
    await choose('#complianceRolloutGroup', 'Staldfolk');
    await check(1);

    expect(q<HTMLInputElement>('#complianceRolloutStartDate')!.value).toBe('2026-12-21');
    expect(q<HTMLInputElement>('#complianceRolloutStartDate')!.min).toBe('2026-12-16');
    expect(q('#complianceRolloutStartDateError')).toBeNull();
    expect(runDisabled()).toBe(false);

    await input('#complianceRolloutStartDate', '2026-12-15');
    expect(text('#complianceRolloutStartDateError')).toBe('Startdatoen må ikke ligge før i dag');
    expect(runDisabled()).toBe(true);
    expect(q<HTMLButtonElement>('#complianceRolloutPreviewBtn')!.disabled).toBe(true);

    await input('#complianceRolloutStartDate', '2026-12-16');
    expect(q('#complianceRolloutStartDateError')).toBeNull();
    await click('#complianceRolloutRunBtn');

    // The plain local date, never the UTC date of local midnight.
    const sent = rollouts.createRollout.mock.calls[0][0] as ControlRolloutModel;
    expect(sent.defaultStartDate).toBe('2026-12-16');
    expect(sent).toMatchObject({id: 0, controlSetId: 9, name: 'Miljøtilsyn', defaultWorkerTagId: 5, startHour: 7,
      duration: 1});
  });

  it('marks every property where the group has no members and blocks Kør until each gets another group or is removed', async () => {
    await render();
    await choose('#complianceRolloutGroup', 'Staldfolk');
    await check(1);
    await check(2);
    await check(3);

    expect(rollouts.checkGroup).toHaveBeenLastCalledWith(5, [1, 2, 3]);
    expect(q('#complianceRolloutNoMembers-1')).toBeNull();
    expect(text('#complianceRolloutNoMembers-2')).toContain('Gruppen har ingen medarbejdere på ejendommen');
    expect(text('#complianceRolloutNoMembers-2')).toContain('Vælg en anden gruppe eller fjern ejendommen');
    expect(q('#complianceRolloutNoMembers-3')).not.toBeNull();
    expect(runDisabled()).toBe(true);

    await choose('#complianceRolloutPropertyGroup-2', 'Mark');
    expect(q('#complianceRolloutNoMembers-2')).toBeNull();
    expect(q('#complianceRolloutNoMembers-3')).not.toBeNull();
    expect(runDisabled()).toBe(true);

    await click('#complianceRolloutPropertyRemove-3');
    expect(q<HTMLInputElement>('#complianceRolloutPropertyCheck-3')!.checked).toBe(false);
    expect(runDisabled()).toBe(false);

    await click('#complianceRolloutRunBtn');
    const sent = rollouts.createRollout.mock.calls[0][0] as ControlRolloutModel;
    expect(sent.properties.map(p => [p.propertyId, p.workerTagId])).toEqual([[1, null], [2, 6]]);
    expect(rollouts.startRun).toHaveBeenCalledWith(40);
    expect(text('#complianceRunProgressText')).toBe('Ejendom 2 af 2');
  });

  it('saves and previews before running, and runs the previewed rollout', async () => {
    await render();
    await choose('#complianceRolloutGroup', 'Staldfolk');
    await check(1);

    await click('#complianceRolloutPreviewBtn');
    expect(rollouts.preview).toHaveBeenCalledWith(40);
    expect(q('#complianceRolloutPreview')).not.toBeNull();

    await click('#complianceRolloutRunBtn');
    expect(rollouts.createRollout).toHaveBeenCalledTimes(1);
    expect(rollouts.startRun).toHaveBeenCalledWith(40);
  });

  it('opens the set\'s existing rollout and keeps a past start date from being sent', async () => {
    rollouts.getRollouts.mockReturnValue(of({success: true, message: '', model: [
      {id: 33, name: 'Miljøtilsyn 2026', controlSetId: 9, setName: 'Miljøtilsyn', propertyCount: 1, lastRun: null},
      {id: 34, name: 'Andet', controlSetId: 8, setName: 'Andet sæt', propertyCount: 1, lastRun: null},
      // Another set with the same name: told apart by its id.
      {id: 35, name: 'Kopi', controlSetId: 12, setName: 'Miljøtilsyn', propertyCount: 1, lastRun: null},
    ]}));
    rollouts.getRollout.mockReturnValue(of({success: true, message: '', model: {
      id: 33, controlSetId: 9, name: 'Miljøtilsyn 2026', defaultStartDate: new Date(Date.UTC(2026, 11, 1)),
      defaultWorkerTagId: 6, startHour: 8.5, duration: 2,
      properties: [{propertyId: 1, propertyName: 'Hovedgården', workerTagId: null, groupHasMembers: true}],
    }}));
    await render();

    expect(rollouts.getRollout).toHaveBeenCalledWith(33);
    expect(Array.from(q<HTMLSelectElement>('#complianceRolloutChoice')!.options).map(o => o.textContent!.trim()))
      .toEqual(['Ny udrulning', 'Miljøtilsyn 2026']);
    expect(q<HTMLInputElement>('#complianceRolloutStartDate')!.value).toBe('2026-12-21');
    await click('#complianceRolloutRunBtn');
    expect(rollouts.updateRollout.mock.calls[0][0]).toMatchObject({id: 33, defaultWorkerTagId: 6, startHour: 8.5,
      duration: 2, defaultStartDate: '2026-12-21'});
    expect(rollouts.startRun).toHaveBeenCalledWith(33);
  });

  it('counts only the latest group check, and waits for it before Kør', async () => {
    const answers: Subject<any>[] = [];
    rollouts.checkGroup.mockImplementation(() => {
      const answer = new Subject<any>();
      answers.push(answer);
      return answer;
    });
    await render();
    await choose('#complianceRolloutGroup', 'Staldfolk');
    await check(2);
    expect(runDisabled()).toBe(true);

    await choose('#complianceRolloutGroup', 'Mark');
    // Mark's answer: members everywhere. Then Staldfolk's late answer, which must not count.
    answers[1].next({success: true, message: '', model: []});
    answers[1].complete();
    answers[0].next({success: true, message: '', model: [2]});
    answers[0].complete();
    await refresh();

    expect(q('#complianceRolloutNoMembers-2')).toBeNull();
    expect(runDisabled()).toBe(false);
  });

  it('keeps the dialog open while a run goes on', async () => {
    const answer = new Subject<any>();
    rollouts.runProperty.mockReturnValue(answer);
    await render();
    await choose('#complianceRolloutGroup', 'Staldfolk');
    await check(1);
    await click('#complianceRolloutRunBtn');

    expect(dialogRef.disableClose).toBe(true);
    expect(q<HTMLButtonElement>('#complianceRolloutCloseBtn')!.disabled).toBe(true);
    fixture.componentInstance.close();
    expect(dialogRef.close).not.toHaveBeenCalled();

    answer.next({success: true, message: '', model: {new: 1, changed: 0, unchanged: 0, leftOut: 0, skipped: 0,
      failed: 0, messages: []}});
    answer.complete();
    await refresh();
    expect(dialogRef.disableClose).toBe(false);
    await click('#complianceRolloutCloseBtn');
    expect(dialogRef.close).toHaveBeenCalledWith(40);
  });

  // The global `.flex-column` (styles.scss) sets `flex: 1 0 0`; on mat-dialog-content, a scrolling flex item of the
  // dialog surface, that collapses the body to 0 px (zn shard: an empty dialog). The column lives one level down.
  it('keeps flex-column off mat-dialog-content, so the body is not collapsed to 0 px', async () => {
    await render();
    const content = q<HTMLElement>('[mat-dialog-content]')!;
    expect(content).not.toBeNull();
    expect(content.classList.contains('flex-column')).toBe(false);
    expect(Array.from(content.children).some(child => child.classList.contains('flex-column')), 'the inner column')
      .toBe(true);
  });
});
