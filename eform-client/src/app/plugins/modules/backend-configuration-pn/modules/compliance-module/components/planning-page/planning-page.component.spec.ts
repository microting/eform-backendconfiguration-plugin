import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {parseJSON} from 'date-fns';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService} from '../../../../services';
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

  beforeEach(() => {
    planning = structuredClone(PLANNING);
    dialogResult = undefined;
    service = {
      getPlanning: vi.fn(() => of({success: true, message: '', model: structuredClone(planning)})),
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
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(CompliancePlanningPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const rowEl = (linkId: number) => q<HTMLTableRowElement>(`tr[data-link-id="${linkId}"]`)!;
  const cells = (linkId: number) => Array.from(rowEl(linkId).querySelectorAll('td')).slice(1, 8)
    .map(td => td.textContent!.trim().replace(/\s+/g, ' '));

  function click(selector: string): void {
    q<HTMLButtonElement>(selector)!.click();
    detectChanges(fixture);
  }

  function select(...linkIds: number[]): void {
    for (const id of linkIds) {
      q<HTMLInputElement>(`#compliancePlanningSelect-${id}`)!.click();
    }
    detectChanges(fixture);
  }

  it('shows each control with place, rhythm, start, group, effective state and change, and the Udeladt list with Luk',
    async () => {
      await render();

      expect(service.getPlanning).toHaveBeenCalledWith(11);
      expect(text('#compliancePlanningTitle')).toBe('Planlægning');
      expect(text('label[for="compliancePlanningProperty"]')).toBe('Ejendom');
      expect(text('#compliancePlanningLocationsBtn')).toBe('Områder');
      expect(Array.from(fixture.nativeElement.querySelectorAll('#compliancePlanningTable thead th'))
        .slice(1, 8).map((th: any) => th.textContent.trim()))
        .toEqual(['Kontrol', 'Sted', 'Rytme', 'Start', 'Gruppe', 'Status', 'Ændring']);
      expect(cells(1)).toEqual(['Vandsystem', '–', 'Hver måned', '06-01-2027', 'Staldfolk', 'Kører', '–']);
      expect(cells(2)).toEqual(['Gyllebeholder', 'Tank 2', 'Hver 3. md.', '06-01-2027', 'Staldfolk', 'Ikke startet',
        'Ny']);
      expect(cells(3).slice(0, 6)).toEqual(['Fodersystem', 'Stald 1', 'Hver uge', '—', 'Staldfolk', 'Ikke startet']);
      expect(text(`tr[data-link-id="4"] .planning-state`)).toBe('Lukket');
      expect(text(`tr[data-link-id="8"] .planning-state`)).toBe('Sat på pause');
      expect(text(`tr[data-link-id="6"] .planning-state`)).toBe('Ikke oprettet endnu');

      expect(text('#compliancePlanningLeftOut')).toContain('Udeladt');
      expect(text('#compliancePlanningLeftOut-9')).toContain('Ventilation (Kører)');
      click('#compliancePlanningLeftOutClose-9');
      click('#compliancePlanningCloseConfirmBtn');
      expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.Close, linkIds: [9]});
      expect(service.getPlanning).toHaveBeenCalledTimes(2);
    });

  it('offers Start valgte, Sæt på pause and Luk for the selection, and Opret igen only for closed or deleted controls',
    async () => {
      await render();
      expect(text('#compliancePlanningStartBtn')).toBe('Start valgte');
      expect(text('#compliancePlanningPauseBtn')).toBe('Sæt på pause');
      expect(text('#compliancePlanningResumeBtn')).toBe('Genoptag');
      expect(text('#compliancePlanningCloseBtn')).toBe('Luk');
      for (const id of ['Start', 'Pause', 'Resume', 'Close']) {
        expect(q<HTMLButtonElement>(`#compliancePlanning${id}Btn`)!.disabled).toBe(true);
      }

      select(1, 2);
      expect(q<HTMLButtonElement>('#compliancePlanningStartBtn')!.disabled).toBe(false);
      expect(q<HTMLButtonElement>('#compliancePlanningPauseBtn')!.disabled).toBe(false);
      expect(q<HTMLButtonElement>('#compliancePlanningResumeBtn')!.disabled).toBe(true);
      expect(q<HTMLButtonElement>('#compliancePlanningCloseBtn')!.disabled).toBe(false);

      // Pause acts on the running ones of the selection only.
      click('#compliancePlanningPauseBtn');
      expect(service.applyAction).toHaveBeenLastCalledWith({action: ControlPlanningAction.Pause, linkIds: [1]});

      select(1, 6);
      click('#compliancePlanningCloseBtn');
      click('#compliancePlanningCloseConfirmBtn');
      expect(service.applyAction).toHaveBeenLastCalledWith({action: ControlPlanningAction.Close, linkIds: [1, 6]});

      // "Opret igen": closed and deleted-outside controls only; never the one whose task is not made yet.
      expect(q('#compliancePlanningRecreate-4')).not.toBeNull();
      expect(q('#compliancePlanningRecreate-5')).not.toBeNull();
      for (const id of [1, 2, 3, 6, 8]) {
        expect(q(`#compliancePlanningRecreate-${id}`)).toBeNull();
      }
      expect(text('#compliancePlanningRecreate-4')).toBe('Opret igen');
      click('#compliancePlanningRecreate-5');
      expect(service.applyAction).toHaveBeenLastCalledWith({action: ControlPlanningAction.Recreate, linkIds: [5]});
    });

  it('starts the not-started ones of the selection from the start dialog, regrouping only rows in another group',
    async () => {
      planning.controls[2].workerTagId = 9;
      await render();
      select(1, 2, 3);
      dialogResult = {startDate: '2027-02-01', workerTagId: 9};
      click('#compliancePlanningStartBtn');

      expect(dialog.open).toHaveBeenCalledWith(ComplianceStartDialogComponent, expect.objectContaining({
        data: expect.objectContaining({mode: 'start', propertyId: 11}),
      }));
      expect(dialog.open.mock.calls[0][1].data.rows.map((r: ControlPlanningRowModel) => r.linkId)).toEqual([2, 3]);
      expect(service.applyAction.mock.calls.map(c => c[0])).toEqual([
        {action: ControlPlanningAction.ChangeGroup, linkIds: [2], workerTagId: 9},
        {action: ControlPlanningAction.Start, linkIds: [2, 3], startDate: '2027-02-01'},
      ]);
    });

  it('starts only the controls whose group change was accepted, and stops on a refused request', async () => {
    await render();
    service.applyAction.mockReturnValueOnce(of({success: true, message: '', model: [
      {linkId: 2, success: false, message: 'Gruppen har ingen medarbejdere på ejendommen'},
      {linkId: 3, success: true, message: ''},
    ]}));
    select(2, 3);
    dialogResult = {startDate: '2027-02-01', workerTagId: 9};
    click('#compliancePlanningStartBtn');
    expect(service.applyAction).toHaveBeenLastCalledWith(
      {action: ControlPlanningAction.Start, linkIds: [3], startDate: '2027-02-01'});
    expect(text('#compliancePlanningErrors')).toBe('Gyllebeholder: Gruppen har ingen medarbejdere på ejendommen');

    // A refusal of the whole group change: nothing is started, and the server's reason is shown.
    service.applyAction.mockClear();
    service.applyAction.mockReturnValueOnce(of({success: false, message: 'Kontrollen findes ikke'}));
    select(2, 3);
    click('#compliancePlanningStartBtn');
    expect(service.applyAction).toHaveBeenCalledTimes(1);
    expect(text('#compliancePlanningError')).toBe('Kontrollen findes ikke');
  });

  it('resumes the paused ones after the dialog\'s notice, and nothing when it is cancelled', async () => {
    await render();
    select(8);
    dialogResult = undefined;
    click('#compliancePlanningResumeBtn');
    expect(dialog.open).toHaveBeenLastCalledWith(ComplianceStartDialogComponent, expect.objectContaining({
      data: expect.objectContaining({mode: 'resume'}),
    }));
    expect(service.applyAction).not.toHaveBeenCalled();

    dialogResult = true;
    click('#compliancePlanningResumeBtn');
    expect(service.applyAction).toHaveBeenLastCalledWith({action: ControlPlanningAction.Resume, linkIds: [8]});
  });

  it('asks "Luk kontrollerne?" before Luk closes the selection: Annuller sends nothing, Luk sends the selected ids',
    async () => {
      await render();
      select(1, 2, 4);
      click('#compliancePlanningCloseBtn');
      expect(service.applyAction).not.toHaveBeenCalled();
      expect(text('#compliancePlanningCloseConfirm .confirm-title')).toBe('Luk kontrollerne?');
      expect(text('#compliancePlanningCloseConfirm .confirm-text')).toBe(
        '2 kontroller lukkes. Medarbejderne får ikke flere runder. Du kan oprette dem igen med Opret igen.');
      expect(text('#compliancePlanningCloseCancelBtn')).toBe('Annuller');
      expect(text('#compliancePlanningCloseConfirmBtn')).toBe('Luk');

      click('#compliancePlanningCloseCancelBtn');
      expect(q('#compliancePlanningCloseConfirm')).toBeNull();
      expect(service.applyAction).not.toHaveBeenCalled();

      click('#compliancePlanningCloseBtn');
      click('#compliancePlanningCloseConfirmBtn');
      // Row 4 is already closed, so only the two open ones are sent.
      expect(service.applyAction).toHaveBeenCalledTimes(1);
      expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.Close, linkIds: [1, 2]});
      expect(q('#compliancePlanningCloseConfirm')).toBeNull();
    });

  it('asks the same before Luk on an Udeladt row, in the singular for one control', async () => {
    await render();
    click('#compliancePlanningLeftOutClose-9');
    expect(service.applyAction).not.toHaveBeenCalled();
    expect(text('#compliancePlanningCloseConfirm .confirm-title')).toBe('Luk kontrollerne?');
    expect(text('#compliancePlanningCloseConfirm .confirm-text')).toBe(
      '1 kontrol lukkes. Medarbejderne får ikke flere runder. Du kan oprette den igen med Opret igen.');

    click('#compliancePlanningCloseCancelBtn');
    expect(service.applyAction).not.toHaveBeenCalled();

    click('#compliancePlanningLeftOutClose-9');
    click('#compliancePlanningCloseConfirmBtn');
    expect(service.applyAction).toHaveBeenCalledTimes(1);
    expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.Close, linkIds: [9]});
  });

  it('clears a waiting Luk when another action starts or the list is read again', async () => {
    await render();
    select(1);
    click('#compliancePlanningCloseBtn');
    expect(q('#compliancePlanningCloseConfirm')).not.toBeNull();
    // Selection stays: Pause is another action, so the frozen ids are dropped.
    click('#compliancePlanningPauseBtn');
    expect(q('#compliancePlanningCloseConfirm')).toBeNull();
    expect(service.applyAction).toHaveBeenCalledTimes(1);
    expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.Pause, linkIds: [1]});

    click('#compliancePlanningLeftOutClose-9');
    expect(q('#compliancePlanningCloseConfirm')).not.toBeNull();
    fixture.componentInstance.reload();
    detectChanges(fixture);
    expect(q('#compliancePlanningCloseConfirm')).toBeNull();
    expect(service.applyAction).toHaveBeenCalledTimes(1);
  });

  it('shows the three "uden for Compliance" states and the two group warnings', async () => {
    planning.controls = [
      row(1, 'A', ControlEffectiveState.PausedOutside, {warnings: ['Gruppen har ingen medarbejdere på ejendommen']}),
      row(2, 'B', ControlEffectiveState.RunningOutside, {warnings: ['Gruppen findes ikke længere']}),
      row(3, 'C', ControlEffectiveState.DeletedOutside),
    ];
    planning.leftOut = [];
    await render();

    expect(text('tr[data-link-id="1"] .planning-state')).toBe('Sat på pause uden for Compliance');
    expect(text('tr[data-link-id="2"] .planning-state')).toBe('Kører (startet uden for Compliance)');
    expect(text('tr[data-link-id="3"] .planning-state')).toBe('Slettet uden for Compliance');
    expect(text('tr[data-link-id="1"] .planning-warning')).toBe('Gruppen har ingen medarbejdere på ejendommen');
    expect(text('tr[data-link-id="2"] .planning-warning')).toBe('Gruppen findes ikke længere');
    expect(q('#compliancePlanningLeftOut')).toBeNull();

    // Outside states map to what the next action does: running outside pauses, paused outside resumes.
    select(1, 2);
    expect(q<HTMLButtonElement>('#compliancePlanningPauseBtn')!.disabled).toBe(false);
    expect(q<HTMLButtonElement>('#compliancePlanningResumeBtn')!.disabled).toBe(false);
  });

  it('shows a pending change with Anvend and its notice', async () => {
    await render();

    expect(text('tr[data-link-id="3"] .planning-pending')).toBe('Ændret i skabelonen: Hver uge → Hver måned');
    expect(text('#compliancePlanningApply-3')).toBe('Anvend');
    expect(q('#compliancePlanningApply-1')).toBeNull();

    click('#compliancePlanningApply-3');
    expect(text('#compliancePlanningApplyConfirm')).toContain('Anvend starter feltrytmen forfra fra næste runde');
    expect(service.applyAction).not.toHaveBeenCalled();
    click('#compliancePlanningApplyConfirmBtn');
    expect(service.applyAction).toHaveBeenCalledWith({action: ControlPlanningAction.ApplyPending, linkIds: [3]});
    expect(q('#compliancePlanningApplyConfirm')).toBeNull();
  });

  it('shows the server\'s Danish refusal per control, and "Områder" opens the chosen property\'s card with its places tree (P3)', async () => {
    await render();
    service.applyAction.mockReturnValueOnce(of({success: true, message: '', model: [
      {linkId: 6, success: false, message: 'Kontrollens opgave er ikke oprettet endnu. Brug Kør igen'},
    ]}));
    select(6);
    click('#compliancePlanningCloseBtn');
    click('#compliancePlanningCloseConfirmBtn');
    expect(text('#compliancePlanningErrors')).toBe('Alarm: Kontrollens opgave er ikke oprettet endnu. Brug Kør igen');

    const opened = dialog.open.mock.calls.length;
    click('#compliancePlanningLocationsBtn');
    await new Promise(resolve => setTimeout(resolve)); // the second navigation waits for the first
    // The property goes into this page's address first (Back from the card returns to it), then the card opens.
    expect(router.navigate.mock.calls).toEqual([
      [[], {queryParams: {propertyId: 11}, replaceUrl: true}],
      [[COMPLIANCE_MODULE_URL, 'properties', 11], {queryParams: {tab: 'areas', places: 'edit'}}],
    ]);
    expect(dialog.open, 'no dialog: the tree lives on the property card').toHaveBeenCalledTimes(opened);

    const propertySelect = q<HTMLSelectElement>('#compliancePlanningProperty')!;
    propertySelect.value = propertySelect.options[1].value;
    propertySelect.dispatchEvent(new Event('change'));
    detectChanges(fixture);
    expect(service.getPlanning).toHaveBeenLastCalledWith(12);
    router.navigate.mockClear();
    click('#compliancePlanningLocationsBtn');
    await new Promise(resolve => setTimeout(resolve)); // the second navigation waits for the first
    expect(router.navigate.mock.calls).toEqual([
      [[], {queryParams: {propertyId: 12}, replaceUrl: true}],
      [[COMPLIANCE_MODULE_URL, 'properties', 12], {queryParams: {tab: 'areas', places: 'edit'}}],
    ]);
  });

  it('opens the first property when no propertyId is given, as before', async () => {
    await render();
    expect(service.getPlanning).toHaveBeenCalledTimes(1);
    expect(service.getPlanning).toHaveBeenCalledWith(11);
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('opens the property of ?propertyId= (the way back from "Områder")', async () => {
    queryParams = {propertyId: '12'};
    await render();
    expect(service.getPlanning).toHaveBeenCalledTimes(1);
    expect(service.getPlanning).toHaveBeenCalledWith(12);
    expect(q<HTMLSelectElement>('#compliancePlanningProperty')!.selectedOptions[0].textContent!.trim()).toBe('Ejendom B');
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('opens the first property when ?propertyId= names an unknown one', async () => {
    queryParams = {propertyId: '99'};
    await render();
    expect(service.getPlanning).toHaveBeenCalledTimes(1);
    expect(service.getPlanning).toHaveBeenCalledWith(11);
  });

  it('leaves the address alone when a property is picked, and the Områder tab carries it', async () => {
    await render();
    const propertySelect = q<HTMLSelectElement>('#compliancePlanningProperty')!;
    propertySelect.value = propertySelect.options[1].value;
    propertySelect.dispatchEvent(new Event('change'));
    detectChanges(fixture);
    await fixture.whenStable();
    expect(service.getPlanning).toHaveBeenLastCalledWith(12);
    expect(router.navigate).not.toHaveBeenCalled();

    const areasTab = q<HTMLAnchorElement>('#complianceModuleTab-areas')!;
    expect(areasTab.getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/areas?propertyId=12`);
    areasTab.click();
    expect(router.navigate).toHaveBeenLastCalledWith([`${COMPLIANCE_MODULE_URL}/areas`], {queryParams: {propertyId: 12}});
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

  it('renders the module tabs with Planlægning active (seven tabs)', async () => {
    await render();

    const links = Array.from(fixture.nativeElement.querySelectorAll('#complianceModuleTabs a.tab')) as HTMLAnchorElement[];
    expect(links.map(a => a.textContent!.trim()))
      .toEqual(['Skabeloner', 'Program', 'Planlægning', 'Områder', 'Kalender', 'Status', 'Rapporter', 'Medarbejdere', 'Ejendomme']);
    expect(links.map(a => a.classList.contains('tab--active'))).toEqual([false, false, true, false, false, false, false, false, false]);
    expect(q('#complianceModuleTab-planning')!.getAttribute('aria-current')).toBe('page');
  });

  // The host's DateInterceptor turns "2027-01-06T00:00:00" into a Date (date-fns parseJSON): "Start" still shows it.
  it('shows a start date that the host\'s DateInterceptor made a Date', async () => {
    expect(formatStartDate(parseJSON('2027-01-06T00:00:00'))).toBe('06-01-2027');
    expect(formatStartDate('2027-01-06T00:00:00')).toBe('06-01-2027');
    expect(formatStartDate(null)).toBe('—');
    planning.controls[0].startDate = parseJSON('2027-01-06T00:00:00');
    await render();
    expect(rowEl(1).textContent).toContain('06-01-2027');
  });
});
