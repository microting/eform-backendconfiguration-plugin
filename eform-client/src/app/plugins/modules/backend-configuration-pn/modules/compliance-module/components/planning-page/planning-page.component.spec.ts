import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {parseJSON} from 'date-fns';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService, BackendConfigurationPnWorkerTagsService} from '../../../../services';
import {
  CompliancePlanningModel,
  ControlChange,
  ControlEffectiveState,
  ControlPlanningAction,
  ControlPlanningRowModel,
} from '../../models/compliance-planning.models';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {ComplianceStartDialogComponent} from '../start-dialog/start-dialog.component';
import {CompliancePlanningPageComponent, formatStartDate} from './planning-page.component';

function row(linkId: number, name: string, state: ControlEffectiveState,
             extra: Partial<ControlPlanningRowModel> = {}): ControlPlanningRowModel {
  return {
    linkId, name, placeName: null, rhythmText: 'Hver måned', startDate: null, workerTagId: 7,
    workerTagName: 'Staldfolk', state, stateText: '', lastChange: ControlChange.Unchanged, pendingChangeText: null,
    warnings: [], ownPointsCount: 0, ownPointsLinkId: null, ...extra,
  };
}

const PLANNING: CompliancePlanningModel = {
  controls: [
    row(1, 'Vandsystem', ControlEffectiveState.Running, {startDate: '2027-01-06T00:00:00'}),
    row(2, 'Gyllebeholder', ControlEffectiveState.NotStarted,
      {placeName: 'Tank 2', rhythmText: 'Hver 3. md.', startDate: '2027-01-06T00:00:00', lastChange: ControlChange.New}),
    row(3, 'Fodersystem', ControlEffectiveState.NotStarted,
      {placeName: 'Stald 1', rhythmText: 'Hver uge', pendingChangeText: 'Hver uge → Hver måned', ownPointsCount: 2}),
    row(4, 'Lys', ControlEffectiveState.Closed),
    row(5, 'Varme', ControlEffectiveState.DeletedOutside),
    row(6, 'Alarm', ControlEffectiveState.NotCreated),
    row(8, 'Pumpe', ControlEffectiveState.Paused),
  ],
  leftOut: [row(9, 'Ventilation', ControlEffectiveState.Running, {lastChange: ControlChange.LeftOut})],
};

describe('CompliancePlanningPageComponent', () => {
  let fixture: ComponentFixture<CompliancePlanningPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};
  let queryParams: Record<string, string>;
  let dialogResult: unknown;
  let planning: CompliancePlanningModel;
  let workerTags: {getWorkerTags: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    planning = structuredClone(PLANNING);
    dialogResult = undefined;
    workerTags = {getWorkerTags: vi.fn(() => of({success: true, message: '', model: [
      {id: 7, name: 'Staldfolk', memberSiteIds: [101]},
      {id: 9, name: 'Malkere', memberSiteIds: [102, 103]},
      {id: 12, name: 'Tom gruppe', memberSiteIds: []},
    ]}))};
    service = {
      getPlanning: vi.fn(() => of({success: true, message: '', model: structuredClone(planning)})),
      getSetups: vi.fn(() => of({success: true, message: '', model: [{
        rolloutId: 5, name: 'Vandrunde', properties: [{propertyId: 11, propertyName: 'Ejendom A'}],
      }]})),
      applyAction: vi.fn((model: {linkIds: number[]}) => of({
        success: true, message: '', model: model.linkIds.map(linkId => ({linkId, success: true, message: ''})),
      })),
      createOwnPoints: vi.fn(() => of({success: true, message: '', model: 40})),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of(dialogResult)}))};
    router = {navigate: vi.fn(() => Promise.resolve(true))};
    queryParams = {};
    TestBed.configureTestingModule({
      imports: [CompliancePlanningPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: CompliancePlanningService, useValue: service},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: [
            {id: 11, name: 'Ejendom A'}, {id: 12, name: 'Ejendom B'},
          ]})),
        }},
        {provide: BackendConfigurationPnWorkerTagsService, useValue: workerTags},
        {provide: MatDialog, useValue: dialog},
        {provide: Router, useValue: router},
        {provide: ActivatedRoute, useValue: {get snapshot() {
          return {queryParamMap: convertToParamMap(queryParams)};
        }}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
    document.querySelector('.cdk-overlay-container')?.replaceChildren();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(CompliancePlanningPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  /** The visible label: the element's text without its <mat-icon> ligature names. */
  const labelOf = (el: Element | null): string | null => {
    if (!el) {
      return null;
    }
    const copy = el.cloneNode(true) as Element;
    copy.querySelectorAll('mat-icon').forEach(icon => icon.remove());
    return copy.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  };
  const label = (selector: string) => labelOf(q(selector));
  const card = (linkId: number) => q<HTMLElement>(`#compliancePlanningCard-${linkId}`)!;
  const overlay = (): HTMLElement => document.querySelector('.cdk-overlay-container') as HTMLElement;
  const cardText = (linkId: number, selector: string) =>
    card(linkId).querySelector(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  function click(selector: string): void {
    q<HTMLButtonElement>(selector)!.click();
    detectChanges(fixture);
  }

  /** Opens a card's menu and clicks one of its items (they live in the overlay). */
  function menu(linkId: number, item: 'Close' | 'Recreate'): void {
    click(`#compliancePlanningMenu-${linkId}`);
    (overlay().querySelector(`#compliancePlanning${item}-${linkId}`) as HTMLElement).click();
    detectChanges(fixture);
  }

  function menuItems(linkId: number): string[] {
    click(`#compliancePlanningMenu-${linkId}`);
    return Array.from(overlay().querySelectorAll('button[mat-menu-item]')).map(b => b.id);
  }

  it('shows one card per control with name, place, rhythm, group, start date and state, and the Udeladt list with Luk',
    async () => {
      await render();

      expect(service.getPlanning).toHaveBeenCalledWith(11);
      expect(text('#compliancePlanningTitle')).toBe('Egenkontrol');
      // The Skallen property page has no STED column, no table and no "Områder".
      expect(q('#compliancePlanningTable')).toBeNull();
      expect(q('#compliancePlanningLocationsBtn')).toBeNull();
      expect(q('#compliancePlanningSelectAll')).toBeNull();
      expect(cardText(1, '.planning-task-title')).toBe('Vandsystem');
      expect(cardText(1, '.planning-task-rhythm')).toBe('Hver måned');
      expect(cardText(2, '.planning-task-place')).toBe('Tank 2');
      expect(cardText(2, '.planning-task-rhythm')).toBe('Hver 3. md.');
      expect(cardText(2, '.planning-task-change')).toBe('Ny');
      expect(label('#compliancePlanningAssigned-1')).toBe('Staldfolk');
      expect(q<HTMLInputElement>('#compliancePlanningStartDate-1')!.value).toBe('2027-01-06');
      expect(q<HTMLInputElement>('#compliancePlanningStartDate-3')!.value).toBe('');
      expect(text('#compliancePlanningCard-1 .planning-state')).toBe('Kører');
      expect(text('#compliancePlanningCard-2 .planning-state')).toBe('Ikke startet');
      expect(text('#compliancePlanningCard-4 .planning-state')).toBe('Lukket');
      expect(text('#compliancePlanningCard-8 .planning-state')).toBe('Sat på pause');
      expect(text('#compliancePlanningCard-6 .planning-state')).toBe('Ikke oprettet endnu');
      // A closed control cannot be re-dated or re-assigned.
      expect(q('#compliancePlanningAssign-4')).toBeNull();
      expect(text('#compliancePlanningStartDate-4')).toBe('—');

      expect(text('#compliancePlanningLeftOut')).toContain('Udeladt');
      expect(text('#compliancePlanningLeftOut-9')).toContain('Ventilation (Kører)');
      click('#compliancePlanningLeftOutClose-9');
      click('#compliancePlanningCloseConfirmBtn');
      expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.Close, linkIds: [9]});
      expect(service.getPlanning).toHaveBeenCalledTimes(2);
    });

  it('the head counts what runs, is paused and is planned, and starts the planned ones', async () => {
    await render();

    expect(label('#compliancePlanningBackToSetups')).toBe('Planlægning');
    expect(text('#compliancePlanningHeadChipRunning')).toBe('1 kører');
    expect(text('#compliancePlanningHeadChipPaused')).toBe('1 på pause');
    // Planned = a start date and a group: 1 (running), 2 (not started) and the closed rows without a date do not count.
    expect(text('#compliancePlanningPlannedChip')).toBe('2 af 7 planlagt');
    expect(label('#compliancePlanningStartPlannedBtn')).toBe('Start 1 planlagte');

    click('#compliancePlanningStartPlannedBtn');
    expect(service.applyAction).toHaveBeenCalledTimes(1);
    expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.Start, linkIds: [2]});
  });

  it('says "Alle planlagt" and turns "Start planlagte" off when nothing waits to start', async () => {
    planning.controls = [
      row(1, 'A', ControlEffectiveState.Running, {startDate: '2027-01-06T00:00:00'}),
      row(2, 'B', ControlEffectiveState.Paused, {startDate: '2027-01-06T00:00:00'}),
    ];
    await render();

    expect(text('#compliancePlanningPlannedChip')).toBe('Alle planlagt');
    expect(label('#compliancePlanningStartPlannedBtn')).toBe('Start planlagte');
    expect(q<HTMLButtonElement>('#compliancePlanningStartPlannedBtn')!.disabled).toBe(true);
  });

  it('"Start opgave" is off until the card has a start date and a group, and starts that card only', async () => {
    await render();

    expect(label('#compliancePlanningStart-2')).toBe('Start opgave');
    expect(q<HTMLButtonElement>('#compliancePlanningStart-3')!.disabled).toBe(true);
    expect(q('#compliancePlanningStart-3')!.getAttribute('title')).toBe('Sæt startdato og tildel en medarbejdergruppe først');
    expect(q('#compliancePlanningStart-1')).toBeNull();

    click('#compliancePlanningStart-2');
    expect(service.applyAction).toHaveBeenCalledTimes(1);
    expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.Start, linkIds: [2]});
  });

  it('a card without a group is not planned, even with a start date', async () => {
    planning.controls = [row(1, 'A', ControlEffectiveState.NotStarted, {startDate: '2027-01-06T00:00:00', workerTagId: 0, workerTagName: ''})];
    await render();

    expect(q<HTMLButtonElement>('#compliancePlanningStart-1')!.disabled).toBe(true);
    expect(q('#compliancePlanningAssigned-1')).toBeNull();
    expect(text('#compliancePlanningPlannedChip')).toBe('0 af 1 planlagt');
  });

  it('"Sæt på pause" pauses a running card; "Genoptag" resumes a paused one after the dialog\'s notice', async () => {
    await render();
    expect(q('#compliancePlanningPause-2')).toBeNull();
    expect(q('#compliancePlanningResume-1')).toBeNull();

    click('#compliancePlanningPause-1');
    expect(service.applyAction).toHaveBeenLastCalledWith({action: ControlPlanningAction.Pause, linkIds: [1]});

    dialogResult = undefined;
    click('#compliancePlanningResume-8');
    expect(dialog.open).toHaveBeenLastCalledWith(ComplianceStartDialogComponent, expect.objectContaining({
      data: expect.objectContaining({rows: [expect.objectContaining({linkId: 8})]}),
    }));
    expect(service.applyAction).toHaveBeenCalledTimes(1);

    dialogResult = true;
    click('#compliancePlanningResume-8');
    expect(service.applyAction).toHaveBeenLastCalledWith({action: ControlPlanningAction.Resume, linkIds: [8]});
  });

  it('the card menu has Luk for open controls and Opret igen for closed or deleted ones only', async () => {
    await render();

    expect(menuItems(1)).toEqual(['compliancePlanningClose-1']);
    document.querySelector('.cdk-overlay-container')?.replaceChildren();
    expect(menuItems(4)).toEqual(['compliancePlanningRecreate-4']);
    document.querySelector('.cdk-overlay-container')?.replaceChildren();
    expect(menuItems(5)).toEqual(['compliancePlanningRecreate-5', 'compliancePlanningClose-5']);
    document.querySelector('.cdk-overlay-container')?.replaceChildren();
    // The control whose task is not made yet can be closed, never re-created.
    expect(menuItems(6)).toEqual(['compliancePlanningClose-6']);
  });

  it('"Opret igen" re-creates a closed control', async () => {
    await render();

    menu(4, 'Recreate');

    expect(service.applyAction).toHaveBeenLastCalledWith({action: ControlPlanningAction.Recreate, linkIds: [4]});
  });

  it('asks "Luk kontrollerne?" before Luk in the menu closes the card: Annuller sends nothing, Luk sends the id',
    async () => {
      await render();
      menu(2, 'Close');
      expect(service.applyAction).not.toHaveBeenCalled();
      expect(text('#compliancePlanningCloseConfirm .confirm-title')).toBe('Luk kontrollerne?');
      expect(text('#compliancePlanningCloseConfirm .confirm-text')).toBe(
        '1 kontrol lukkes. Medarbejderne får ikke flere runder. Du kan oprette den igen med Opret igen.');
      expect(text('#compliancePlanningCloseCancelBtn')).toBe('Annuller');
      expect(text('#compliancePlanningCloseConfirmBtn')).toBe('Luk');

      click('#compliancePlanningCloseCancelBtn');
      expect(q('#compliancePlanningCloseConfirm')).toBeNull();
      expect(service.applyAction).not.toHaveBeenCalled();

      menu(2, 'Close');
      click('#compliancePlanningCloseConfirmBtn');
      expect(service.applyAction).toHaveBeenCalledTimes(1);
      expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.Close, linkIds: [2]});
      expect(q('#compliancePlanningCloseConfirm')).toBeNull();
    });

  it('asks the same before Luk on an Udeladt row, and drops a waiting Luk when the list is read again', async () => {
    await render();
    click('#compliancePlanningLeftOutClose-9');
    expect(service.applyAction).not.toHaveBeenCalled();
    expect(text('#compliancePlanningCloseConfirm .confirm-title')).toBe('Luk kontrollerne?');

    fixture.componentInstance.reload();
    detectChanges(fixture);
    expect(q('#compliancePlanningCloseConfirm')).toBeNull();
    expect(service.applyAction).not.toHaveBeenCalled();
  });

  it('"Tildel" lists the property\'s groups with members; picking one changes the card\'s group', async () => {
    await render();
    expect(workerTags.getWorkerTags).toHaveBeenCalledWith(11);
    expect(q('#compliancePlanningGroups-2')).toBeNull();

    click('#compliancePlanningAssign-2');
    expect(text('#compliancePlanningGroups-2')).toContain('Medarbejdergrupper med adgang til ejendommen');
    expect(Array.from(fixture.nativeElement.querySelectorAll('#compliancePlanningGroups-2 button'))
      .map((b: any) => labelOf(b))).toEqual(['Staldfolk (1)', 'Malkere (2)']);
    // The icon marks the assigned group: check on it, group on the others.
    expect(Array.from(fixture.nativeElement.querySelectorAll('#compliancePlanningGroups-2 button mat-icon'))
      .map((i: any) => i.textContent.trim())).toEqual(['check', 'group']);

    click('#compliancePlanningGroup-2-9');
    expect(service.applyAction).toHaveBeenCalledTimes(1);
    expect(service.applyAction).toHaveBeenCalledWith(
      {action: ControlPlanningAction.ChangeGroup, linkIds: [2], workerTagId: 9});
    expect(q('#compliancePlanningGroups-2')).toBeNull();

    // The group the card already has sends nothing.
    click('#compliancePlanningAssign-2');
    click('#compliancePlanningGroup-2-7');
    expect(service.applyAction).toHaveBeenCalledTimes(1);
  });

  it('changing the date of a card sends ChangeStartDate for that card; the same or an empty date sends nothing',
    async () => {
      await render();
      const input = q<HTMLInputElement>('#compliancePlanningStartDate-2')!;

      input.value = '2027-02-01';
      input.dispatchEvent(new Event('change'));
      expect(service.applyAction).toHaveBeenCalledTimes(1);
      expect(service.applyAction).toHaveBeenCalledWith(
        {action: ControlPlanningAction.ChangeStartDate, linkIds: [2], startDate: '2027-02-01'});

      input.value = '2027-01-06';
      input.dispatchEvent(new Event('change'));
      input.value = '';
      input.dispatchEvent(new Event('change'));
      expect(service.applyAction).toHaveBeenCalledTimes(1);
    });

  it('shows the server\'s Danish refusal per card', async () => {
    await render();
    service.applyAction.mockReturnValueOnce(of({success: true, message: '', model: [
      {linkId: 2, success: false, message: 'Startdatoen er passeret'},
    ]}));

    const input = q<HTMLInputElement>('#compliancePlanningStartDate-2')!;
    input.value = '2020-01-01';
    input.dispatchEvent(new Event('change'));
    detectChanges(fixture);

    expect(text('#compliancePlanningErrors')).toBe('Gyllebeholder: Startdatoen er passeret');
  });

  it('shows the three "uden for Compliance" states and the two group warnings', async () => {
    planning.controls = [
      row(1, 'A', ControlEffectiveState.PausedOutside, {warnings: ['Gruppen har ingen medarbejdere på ejendommen']}),
      row(2, 'B', ControlEffectiveState.RunningOutside, {warnings: ['Gruppen findes ikke længere']}),
      row(3, 'C', ControlEffectiveState.DeletedOutside),
    ];
    planning.leftOut = [];
    await render();

    expect(text('#compliancePlanningCard-1 .planning-state')).toBe('Sat på pause uden for Compliance');
    expect(text('#compliancePlanningCard-2 .planning-state')).toBe('Kører (startet uden for Compliance)');
    expect(text('#compliancePlanningCard-3 .planning-state')).toBe('Slettet uden for Compliance');
    expect(text('#compliancePlanningCard-1 .planning-warning')).toBe('Gruppen har ingen medarbejdere på ejendommen');
    expect(text('#compliancePlanningCard-2 .planning-warning')).toBe('Gruppen findes ikke længere');
    expect(q('#compliancePlanningLeftOut')).toBeNull();

    // Outside states map to what the card offers: running outside pauses, paused outside resumes.
    expect(q('#compliancePlanningPause-2')).not.toBeNull();
    expect(q('#compliancePlanningResume-1')).not.toBeNull();
  });

  it('shows a pending change with Anvend and its notice', async () => {
    await render();

    expect(text('#compliancePlanningCard-3 .planning-pending')).toContain('Ændret i skabelonen: Hver uge → Hver måned');
    expect(text('#compliancePlanningApply-3')).toBe('Anvend');
    expect(q('#compliancePlanningApply-1')).toBeNull();

    click('#compliancePlanningApply-3');
    expect(text('#compliancePlanningApplyConfirm')).toContain('Anvend starter feltrytmen forfra fra næste runde');
    expect(service.applyAction).not.toHaveBeenCalled();
    click('#compliancePlanningApplyConfirmBtn');
    expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.ApplyPending, linkIds: [3]});
    expect(q('#compliancePlanningApplyConfirm')).toBeNull();
  });

  it('opens the first property when no propertyId is given, as before', async () => {
    await render();
    expect(service.getPlanning).toHaveBeenCalledTimes(1);
    expect(service.getPlanning).toHaveBeenCalledWith(11);
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('opens the property of ?propertyId= (a page opened without a setup keeps its select)', async () => {
    queryParams = {propertyId: '12'};
    await render();
    expect(service.getPlanning).toHaveBeenCalledTimes(1);
    expect(service.getPlanning).toHaveBeenCalledWith(12);
    expect(q<HTMLSelectElement>('#compliancePlanningProperty')!.selectedOptions[0].textContent!.trim()).toBe('Ejendom B');
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('opened from a setup it reads that setup\'s controls, shows the property and setup names and goes back to the list',
    async () => {
      queryParams = {rolloutId: '5', propertyId: '11'};
      await render();

      expect(service.getPlanning).toHaveBeenCalledWith(11, 5);
      expect(text('#compliancePlanningPropertyName')).toBe('Ejendom A');
      expect(text('#compliancePlanningSetupName')).toBe('Vandrunde');
      expect(q('#compliancePlanningProperty')).toBeNull();

      click('#compliancePlanningBackToSetups');
      expect(router.navigate).toHaveBeenCalledWith([COMPLIANCE_MODULE_URL + '/planning']);
    });

  it('opens the first property when ?propertyId= names an unknown one', async () => {
    queryParams = {propertyId: '99'};
    await render();
    expect(service.getPlanning).toHaveBeenCalledTimes(1);
    expect(service.getPlanning).toHaveBeenCalledWith(11);
  });

  it('leaves the address alone when a property is picked, and the tab carries it', async () => {
    await render();
    const propertySelect = q<HTMLSelectElement>('#compliancePlanningProperty')!;
    propertySelect.value = propertySelect.options[1].value;
    propertySelect.dispatchEvent(new Event('change'));
    detectChanges(fixture);
    await fixture.whenStable();
    expect(service.getPlanning).toHaveBeenLastCalledWith(12);
    expect(workerTags.getWorkerTags).toHaveBeenLastCalledWith(12);
    expect(router.navigate).not.toHaveBeenCalled();

    const planningTab = q<HTMLAnchorElement>('#complianceModuleTab-planning')!;
    expect(planningTab.getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/planning?propertyId=12`);
  });

  function pickSecondProperty(): void {
    const propertySelect = q<HTMLSelectElement>('#compliancePlanningProperty')!;
    propertySelect.value = propertySelect.options[1].value;
    propertySelect.dispatchEvent(new Event('change'));
    detectChanges(fixture);
  }

  it('replaces ?propertyId= in the address (replaceUrl) when a property is picked and the address already names one',
    async () => {
      queryParams = {propertyId: '11'};
      await render();
      expect(router.navigate).not.toHaveBeenCalled();

      pickSecondProperty();
      await fixture.whenStable();

      expect(service.getPlanning).toHaveBeenLastCalledWith(12);
      expect(router.navigate.mock.calls).toEqual([[[], {queryParams: {propertyId: 12}, replaceUrl: true}]]);
    });

  it('does not touch the address when a property is picked and the address names none', async () => {
    queryParams = {};
    await render();

    pickSecondProperty();
    await fixture.whenStable();

    expect(service.getPlanning).toHaveBeenLastCalledWith(12);
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('renders the Egenkontrol tabs with Planlægning active', async () => {
    await render();

    const links = Array.from(fixture.nativeElement.querySelectorAll('#complianceModuleTabs a')) as HTMLAnchorElement[];
    expect(links.map(a => a.querySelector('.compliance-module-tab__label')!.textContent!.trim()))
      .toEqual(['Program', 'Planlægning', 'Kalender', 'Status', 'Rapporter']);
    expect(links.map(a => a.classList.contains('mdc-tab--active'))).toEqual([false, true, false, false, false]);
  });

  // The host's DateInterceptor turns "2027-01-06T00:00:00" into a Date (date-fns parseJSON): the card still shows it.
  it('shows a start date that the host\'s DateInterceptor made a Date', async () => {
    expect(formatStartDate(parseJSON('2027-01-06T00:00:00'))).toBe('06-01-2027');
    expect(formatStartDate('2027-01-06T00:00:00')).toBe('06-01-2027');
    expect(formatStartDate(null)).toBe('—');
    planning.controls[0].startDate = parseJSON('2027-01-06T00:00:00');
    await render();
    expect(q<HTMLInputElement>('#compliancePlanningStartDate-1')!.value).toBe('2027-01-06');
  });
});
