import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {PropertyOverviewRow} from '../../models/compliance-properties.models';
import {ControlRolloutModel, ControlRolloutPlanModel} from '../../models/compliance-rollouts.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {ComplianceRolloutsService} from '../../services/compliance-rollouts.service';
import {ComplianceRunPageComponent, matchesSearch, missingText, sortProperties} from './run-page.component';

const row = (id: number, name: string, extra: Partial<PropertyOverviewRow> = {}): PropertyOverviewRow => ({
  id, name, address: null, street: null, zipCode: null, city: null, chr: null, cvr: null, ownerName: null,
  openTypedAreaCount: 0, typeColours: [], ...extra,
});

const PROPERTIES = [
  row(3, 'Lokation 1', {address: 'Adresse 1', chr: '12345'}),
  row(1, 'abc', {address: 'hbjjbjk', chr: 'hjhvjvh'}),
  row(2, 'Lerhøjgaard I/S', {street: 'Terpagervej 3', city: 'Bramming', zipCode: '6740', ownerName: 'Ole'}),
];

const PLAN: ControlRolloutPlanModel = {
  tasks: [
    {controlSetTemplateId: 50, controlTemplateId: 20, name: 'Vandsystem', folderPath: 'Miljøtilsyn › Kontrolplan',
      fieldCount: 3, rhythmText: 'Hver måned', existsVia: []},
    {controlSetTemplateId: 51, controlTemplateId: 21, name: 'Silo', folderPath: '', fieldCount: 1,
      rhythmText: 'Hver uge', existsVia: [{rolloutName: 'Stald', propertyCount: 1}]},
  ],
  groups: [
    {id: 5, name: 'Miljøteam', propertyCount: 1, propertyIdsWithout: [3]},
    {id: 6, name: 'Staldfolk', propertyCount: 2, propertyIdsWithout: []},
  ],
};

describe('ComplianceRunPageComponent', () => {
  let fixture: ComponentFixture<ComplianceRunPageComponent>;
  let rollouts: Record<string, ReturnType<typeof vi.fn>>;
  let router: {navigate: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    // Wednesday 16 December 2026.
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 16, 10, 0));
    rollouts = {
      getRollouts: vi.fn(() => of({success: true, message: '', model: []})),
      getRollout: vi.fn(),
      plan: vi.fn(() => of({success: true, message: '', model: structuredClone(PLAN)})),
      createRollout: vi.fn(() => of({success: true, message: '', model: 40})),
      updateRollout: vi.fn(() => of({success: true, message: ''})),
      startRun: vi.fn(() => of({success: true, message: '', model: {
        runId: 70, runNumber: 1, propertyIds: [1, 2], startedAt: '', finishedAt: null,
        new: 0, changed: 0, unchanged: 0, leftOut: 0, failed: 0}})),
      runProperty: vi.fn(() => of({success: true, message: '', model: {
        new: 2, changed: 0, unchanged: 0, leftOut: 0, skipped: 0, failed: 0, messages: []}})),
    };
    router = {navigate: vi.fn(() => Promise.resolve(true))};
    TestBed.configureTestingModule({
      imports: [ComplianceRunPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ActivatedRoute, useValue: {snapshot: {paramMap: convertToParamMap({setId: '9'})}}},
        {provide: Router, useValue: router},
        {provide: ComplianceRolloutsService, useValue: rollouts},
        {provide: ComplianceControlSetsService, useValue: {
          getSet: vi.fn(() => of({success: true, message: '', model: {id: 9, name: 'Miljøtilsyn'}}))}},
        {provide: CompliancePropertiesService, useValue: {
          list: vi.fn(() => of({success: true, message: '', model: {total: 3, zipCodes: [], items: PROPERTIES}}))}},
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
    fixture = TestBed.createComponent(ComplianceRunPageComponent);
    await refresh();
  }

  async function refresh(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = (selector: string): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const text = (selector: string): string => q(selector)!.textContent!.trim().replace(/\s+/g, ' ');
  /** The label of the option the select shows; read through selectedIndex because jsdom's selectedOptions collection can lag behind a programmatic value change. */
  const selectedLabel = (selector: string): string => {
    const select = q<HTMLSelectElement>(selector)!;
    return select.options[select.selectedIndex].textContent!;
  };

  async function click(selector: string): Promise<void> {
    q<HTMLButtonElement>(selector)!.click();
    await refresh();
  }

  async function check(selector: string, checked = true): Promise<void> {
    const box = q<HTMLInputElement>(selector)!;
    box.checked = checked;
    box.dispatchEvent(new Event('change'));
    await refresh();
  }

  async function input(selector: string, value: string): Promise<void> {
    const element = q<HTMLInputElement>(selector)!;
    element.value = value;
    element.dispatchEvent(new Event('input'));
    await refresh();
  }

  async function choose(selector: string, label: string): Promise<void> {
    const select = q<HTMLSelectElement>(selector)!;
    select.value = Array.from(select.options).find(o => o.textContent!.trim().startsWith(label))!.value;
    select.dispatchEvent(new Event('change'));
    await refresh();
  }

  /** Step 2's bulk rows: the date and the group on every task that has none. */
  async function fillAll(date: string, group: string): Promise<void> {
    await input('#complianceRunBulkDate', date);
    await click('#complianceRunSetDateAllBtn');
    await choose('#complianceRunBulkGroup', group);
    await click('#complianceRunSetGroupAllBtn');
  }

  /** Step 1 with properties 1 and 3 ticked, then "Næste: Planlæg". */
  async function toStep2(): Promise<void> {
    await render();
    await check('#complianceRunProperty-1');
    await check('#complianceRunProperty-3');
    await click('#complianceRunNextBtn');
  }

  it('step 1 lists the properties by name with Skallen\'s texts and counts the ticked ones', async () => {
    await render();

    expect(text('#complianceRunTitle')).toBe('Miljøtilsyn');
    expect(text('#complianceRunStep1')).toBe('1 Vælg ejendomme');
    expect(text('#complianceRunStep2')).toBe('2 Planlæg');
    // Skallen has no lead on step 1; the buttons sit in the top bar with the step chips; the icon follows the control.
    expect(q('#complianceRunLead1')).toBeNull();
    expect(text('#complianceRunIcon')).toBe('dynamic_feed');
    expect(text('#complianceRunCancelBtn')).toBe('Annullér');
    expect(text('#complianceRunNextLabel')).toBe('Næste');
    expect(q('#complianceRunTopBar #complianceRunNextBtn')).not.toBeNull();
    expect(q<HTMLInputElement>('#complianceRunSearch')!.placeholder).toBe('Søg adresse, CHR eller ejer');
    expect(all('.complianceRunPropertyName').map(x => x.textContent)).toEqual(['abc', 'Lerhøjgaard I/S', 'Lokation 1']);
    expect(text('#complianceRunSelectedCount')).toBe('0 af 3 valgt');

    await check('#complianceRunProperty-2');
    expect(text('#complianceRunSelectedCount')).toBe('1 af 3 valgt');
    await check('#complianceRunSelectAll');
    expect(text('#complianceRunSelectedCount')).toBe('3 af 3 valgt');
    await check('#complianceRunSelectAll', false);
    expect(text('#complianceRunSelectedCount')).toBe('0 af 3 valgt');
  });

  it('step 1 has "Vælg alle viste" (only the shown ones) and "Fravælg alle", and sortable columns', async () => {
    await render();

    expect(text('#complianceRunSelectAllShownBtn')).toBe('Vælg alle viste');
    expect(text('#complianceRunSelectNoneBtn')).toBe('Fravælg alle');
    await input('#complianceRunSearch', 'terpager');
    await click('#complianceRunSelectAllShownBtn');
    expect(text('#complianceRunSelectedCount')).toBe('1 af 3 valgt');
    await input('#complianceRunSearch', '');
    await click('#complianceRunSelectAllShownBtn');
    expect(text('#complianceRunSelectedCount')).toBe('3 af 3 valgt');
    await click('#complianceRunSelectNoneBtn');
    expect(text('#complianceRunSelectedCount')).toBe('0 af 3 valgt');

    expect(all('#complianceRunPropertiesTable th button').map(b => b.textContent!.trim().replace(/\s+/g, ' ')))
      .toEqual(['Adresse arrow_upward', 'Postnr.', 'By', 'CHR', 'Ejer']);
    await click('#complianceRunSort-name');
    expect(all('.complianceRunPropertyName').map(x => x.textContent)).toEqual(['Lokation 1', 'Lerhøjgaard I/S', 'abc']);
    await click('#complianceRunSort-chr');
    expect(all('.complianceRunPropertyName').map(x => x.textContent)).toEqual(['Lerhøjgaard I/S', 'Lokation 1', 'abc']);
    await click('#complianceRunSort-chr');
    expect(all('.complianceRunPropertyName').map(x => x.textContent)).toEqual(['abc', 'Lokation 1', 'Lerhøjgaard I/S']);
  });

  it('refuses Næste without a property and searches address, CHR and owner', async () => {
    await render();
    await click('#complianceRunNextBtn');
    expect(text('#complianceRunError')).toBe('Vælg mindst én ejendom.');
    expect(rollouts['plan']).not.toHaveBeenCalled();

    await input('#complianceRunSearch', 'terpager');
    expect(all('.complianceRunPropertyName').map(x => x.textContent)).toEqual(['Lerhøjgaard I/S']);
    await input('#complianceRunSearch', 'ingen');
    expect(text('#complianceRunNoProperties')).toBe('Ingen ejendomme matcher.');
  });

  it('step 2 shows the tasks, the groups with their coverage and the no-access warning', async () => {
    await toStep2();

    expect(rollouts['plan']).toHaveBeenCalledWith({controlSetId: 9, rolloutId: 0, propertyIds: [1, 3]});
    expect(all('.complianceRunTaskName').map(x => x.textContent)).toEqual(['Vandsystem', 'Silo']);
    expect(text('.complianceRunExistsVia')).toBe('Findes allerede via Stald på 1 ejendomme');
    expect(Array.from(q<HTMLSelectElement>('#complianceRunTaskGroup-0')!.options).map(o => o.textContent!.trim()))
      .toEqual(['Vælg medarbejdergruppe', 'Miljøteam (1 af 2)', 'Staldfolk (2 af 2)']);
    expect(q('.complianceRunNoAccess')).toBeNull();
    expect(all('.complianceRunTaskFolder').map(x => x.textContent!.trim())).toEqual(['Miljøtilsyn › Kontrolplan', '–']);
    expect(q('#complianceRunRerunInfo')).toBeNull();
    expect(text('#complianceRunPlanCount')).toBe('2 opgaver på 2 ejendomme');
    expect(q<HTMLButtonElement>('#complianceRunCancelBtn')!.disabled).toBe(false);
    expect(text('#complianceRunFooter')).toBe('Ejendomme: abc · Lokation 1');
    expect(all('#complianceRunTasksTable th').map(x => x.textContent!.trim()))
      .toEqual(['Opgave', 'Mappe', 'Startdato*', 'Medarbejdergruppe*']);

    await choose('#complianceRunTaskGroup-0', 'Miljøteam');
    // Only the row says it (Skallen has no alert per property above the table).
    expect(q('.complianceRunNoAccess')).toBeNull();
    expect(text('.complianceRunTaskNoAccess')).toBe(
      'Har ikke adgang til 1 af 2 ejendomme – tildeles dér i Planlægning');
  });

  it('step 2 bulk rows fill only the tasks without a value and reset them (Skallen kfaelles/kfgrp)', async () => {
    await toStep2();

    expect(text('label[for="complianceRunBulkDate"]')).toBe('Startdato på alle');
    expect(text('label[for="complianceRunBulkGroup"]')).toBe('Medarbejdergruppe på alle');
    expect(text('#complianceRunSetDateAllBtn')).toContain('Sæt på alle');
    expect(text('#complianceRunResetDatesBtn')).toContain('Nulstil startdatoer');
    expect(text('#complianceRunResetGroupsBtn')).toContain('Nulstil medarbejdergrupper');
    expect(q<HTMLButtonElement>('#complianceRunSetDateAllBtn')!.disabled).toBe(true);
    expect(q<HTMLButtonElement>('#complianceRunResetDatesBtn')!.disabled).toBe(true);
    expect(q<HTMLButtonElement>('#complianceRunResetGroupsBtn')!.disabled).toBe(true);

    await input('#complianceRunBulkDate', '2026-12-01');
    expect(q<HTMLButtonElement>('#complianceRunSetDateAllBtn')!.disabled, 'a past date cannot be set').toBe(true);
    await input('#complianceRunBulkDate', '');
    await input('#complianceRunTaskDate-0', '2027-01-04');
    expect(q<HTMLButtonElement>('#complianceRunResetDatesBtn')!.disabled).toBe(false);
    await input('#complianceRunBulkDate', '2027-02-01');
    await click('#complianceRunSetDateAllBtn');
    expect(q<HTMLInputElement>('#complianceRunTaskDate-0')!.value).toBe('2027-01-04');
    expect(q<HTMLInputElement>('#complianceRunTaskDate-1')!.value).toBe('2027-02-01');

    await choose('#complianceRunBulkGroup', 'Staldfolk');
    await click('#complianceRunSetGroupAllBtn');
    expect(selectedLabel('#complianceRunTaskGroup-0')).toContain('Staldfolk');
    expect(selectedLabel('#complianceRunTaskGroup-1')).toContain('Staldfolk');

    await click('#complianceRunResetDatesBtn');
    expect(q<HTMLInputElement>('#complianceRunTaskDate-0')!.value).toBe('');
    expect(q<HTMLInputElement>('#complianceRunTaskDate-1')!.value).toBe('');
    expect(selectedLabel('#complianceRunTaskGroup-0')).toContain('Staldfolk');
    await click('#complianceRunResetGroupsBtn');
    expect(selectedLabel('#complianceRunTaskGroup-0').trim())
      .toBe('Vælg medarbejdergruppe');
    expect(q<HTMLButtonElement>('#complianceRunResetGroupsBtn')!.disabled).toBe(true);
  });

  it('Gem i Planlægning refuses missing fields, then saves the plan per task, runs and opens Planlægning', async () => {
    await toStep2();
    await click('#complianceRunSaveBtn');
    expect(text('#complianceRunError')).toBe('Sæt startdato og medarbejdergruppe på alle opgaver.');
    expect(rollouts['createRollout']).not.toHaveBeenCalled();

    await input('#complianceRunTaskDate-0', '2027-01-04');
    expect(q('#complianceRunError')).toBeNull();
    await fillAll('2027-01-04', 'Staldfolk');
    expect(q<HTMLInputElement>('#complianceRunTaskDate-1')!.value).toBe('2027-01-04');
    await input('#complianceRunTaskDate-1', '2027-01-11');
    await click('#complianceRunSaveBtn');

    expect(rollouts['createRollout']).toHaveBeenCalledWith(expect.objectContaining({
      id: 0, controlSetId: 9, name: 'Miljøtilsyn', defaultStartDate: '2027-01-04', defaultWorkerTagId: 6,
      startHour: 7, duration: 1, properties: [expect.objectContaining({propertyId: 1}), expect.objectContaining({propertyId: 3})],
      templates: [
        {controlSetTemplateId: 50, startDate: '2027-01-04', workerTagId: 6},
        {controlSetTemplateId: 51, startDate: '2027-01-11', workerTagId: 6},
      ],
    }));
    expect(rollouts['startRun']).toHaveBeenCalledWith(40);
    expect(rollouts['runProperty']).toHaveBeenCalledTimes(2);
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module/planning'],
      {queryParams: {propertyId: 1, rolloutId: 40}});
  });

  it('a rerun ticks the last run\'s properties, keeps its plan, shows the info and updates the same rollout', async () => {
    const stored: ControlRolloutModel = {
      id: 40, controlSetId: 9, name: 'Miljøtilsyn', defaultStartDate: '2027-01-04', defaultWorkerTagId: 6,
      startHour: 8, duration: 2, runCount: 1,
      properties: [{propertyId: 2, propertyName: '', workerTagId: null, groupHasMembers: true}],
      templates: [
        {controlSetTemplateId: 50, startDate: '2027-01-04T00:00:00', workerTagId: 6},
        // A date already past and a group no longer offered: left empty.
        {controlSetTemplateId: 51, startDate: '2026-12-01T00:00:00', workerTagId: 99},
      ],
    };
    rollouts['getRollouts'].mockReturnValue(of({success: true, message: '', model: [
      {id: 12, controlSetId: 8}, {id: 40, controlSetId: 9}]}));
    rollouts['getRollout'].mockReturnValue(of({success: true, message: '', model: stored}));
    await render();

    expect(rollouts['getRollout']).toHaveBeenCalledWith(40);
    expect(q<HTMLInputElement>('#complianceRunProperty-2')!.checked).toBe(true);
    await click('#complianceRunNextBtn');
    expect(rollouts['plan']).toHaveBeenCalledWith({controlSetId: 9, rolloutId: 40, propertyIds: [2]});
    expect(text('#complianceRunRerunInfo')).toContain('Kørslen er kørt før.');
    expect(q<HTMLInputElement>('#complianceRunTaskDate-0')!.value).toBe('2027-01-04');
    expect(q<HTMLInputElement>('#complianceRunTaskDate-1')!.value).toBe('');

    await fillAll('2027-01-04', 'Staldfolk');
    await click('#complianceRunSaveBtn');
    expect(rollouts['updateRollout']).toHaveBeenCalledWith(expect.objectContaining({id: 40, startHour: 8, duration: 2}));
    expect(rollouts['createRollout']).not.toHaveBeenCalled();
    expect(rollouts['startRun']).toHaveBeenCalledWith(40);
  });

  it('a run that fails to start is retried on the saved rollout, never a second one', async () => {
    rollouts['startRun'].mockReturnValueOnce(of({success: false, message: 'Udrulningen kører allerede'}));
    await toStep2();
    await fillAll('2027-01-04', 'Staldfolk');
    await click('#complianceRunSaveBtn');
    expect(text('#complianceRunError')).toBe('Udrulningen kører allerede');

    await click('#complianceRunSaveBtn');
    expect(rollouts['createRollout']).toHaveBeenCalledTimes(1);
    expect(rollouts['updateRollout']).toHaveBeenCalledWith(expect.objectContaining({id: 40}));
    expect(rollouts['startRun']).toHaveBeenCalledTimes(2);
  });

  it('stays on the run\'s outcome when a property failed', async () => {
    rollouts['runProperty'].mockReturnValue(of({success: true, message: '', model: {
      new: 0, changed: 0, unchanged: 0, leftOut: 0, skipped: 0, failed: 1, messages: ['Opgaven kunne ikke oprettes']}}));
    await toStep2();
    await fillAll('2027-01-04', 'Staldfolk');
    await click('#complianceRunSaveBtn');

    expect(router.navigate).not.toHaveBeenCalled();
    expect(text('#complianceRunFailed')).toBe('2');
    await click('#complianceRunOpenPlanningBtn');
    expect(router.navigate).toHaveBeenCalled();
  });

  it('sortProperties sorts by a column, Danish and numeric, ties by name', () => {
    expect(sortProperties(PROPERTIES, 'chr', 1).map(p => p.id)).toEqual([2, 3, 1]);
    expect(sortProperties(PROPERTIES, 'chr', -1).map(p => p.id)).toEqual([1, 3, 2]);
    expect(sortProperties(PROPERTIES, 'name', 1).map(p => p.id)).toEqual([1, 2, 3]);
  });

  it('missingText and matchesSearch', () => {
    expect(missingText(['2027-01-04'], [5])).toBeNull();
    expect(missingText([''], [5])).toBe('Compliance run: Set a start date on every task.');
    expect(missingText(['2027-01-04'], [null])).toBe('Compliance run: Choose a worker group on every task.');
    expect(missingText([''], [0])).toBe('Compliance run: Set a start date on every task.');
    expect(matchesSearch(PROPERTIES[0], '1234')).toBe(true);
    expect(matchesSearch(PROPERTIES[2], 'OLE')).toBe(true);
    expect(matchesSearch(PROPERTIES[1], 'ole')).toBe(false);
  });
});
