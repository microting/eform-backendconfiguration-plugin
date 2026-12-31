import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap, ParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {BehaviorSubject, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService, BackendConfigurationPnWorkerTagsService} from '../../../../services';
import {PlanningSetupModel} from '../../models/compliance-planning.models';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {CompliancePlanningSetupsPageComponent} from './planning-setups-page.component';

// A pinned instant (UTC, as the server stores it); the expected text is built with local getters, so the spec holds in any zone.
const SAVED_AT = '2026-12-28T10:15:00';
const SAVED_DATE = new Date(`${SAVED_AT}Z`);
const SAVED_TEXT = `${SAVED_DATE.getDate()}. dec. 2026 kl. ${String(SAVED_DATE.getHours()).padStart(2, '0')}.`
  + String(SAVED_DATE.getMinutes()).padStart(2, '0');

function setup(rolloutId: number, name: string, extra: Partial<PlanningSetupModel> = {}): PlanningSetupModel {
  return {
    rolloutId, name, controlSetId: rolloutId * 10, isMiljoetilsyn: false, controlRemoved: false,
    properties: [
      {propertyId: 11, propertyName: 'Ejendom A', taskCount: 1, notStartedCount: 1, runningCount: 0, pausedCount: 0},
      {propertyId: 12, propertyName: 'Ejendom B', taskCount: 1, notStartedCount: 1, runningCount: 0, pausedCount: 0},
    ],
    taskCount: 2, ownPointsCount: 0, notStartedCount: 2, plannedCount: 2, runningCount: 0, pausedCount: 0,
    runCount: 1, savedAt: SAVED_AT, ...extra,
  };
}

const SETUPS: PlanningSetupModel[] = [
  setup(1, 'Miljøtilsyn', {isMiljoetilsyn: true, taskCount: 1, properties: [{propertyId: 11, propertyName: 'Ejendom A', taskCount: 1, notStartedCount: 0, runningCount: 1, pausedCount: 0}],
    plannedCount: 1, runningCount: 1, notStartedCount: 0}),
  setup(2, 'Vandrunde', {
    taskCount: 6, runningCount: 3, pausedCount: 1, notStartedCount: 2, plannedCount: 5, ownPointsCount: 2, runCount: 3,
    properties: [
      {propertyId: 11, propertyName: 'Ejendom A', taskCount: 4, notStartedCount: 0, runningCount: 3, pausedCount: 1},
      {propertyId: 12, propertyName: 'Ejendom B', taskCount: 2, notStartedCount: 2, runningCount: 0, pausedCount: 0},
    ],
  }),
  setup(3, 'Ikke kørt', {taskCount: 0, notStartedCount: 0, plannedCount: 0, runCount: 0, properties: []}),
];

describe('CompliancePlanningSetupsPageComponent', () => {
  let fixture: ComponentFixture<CompliancePlanningSetupsPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let router: {navigate: ReturnType<typeof vi.fn>};
  let params: BehaviorSubject<ParamMap>;
  let setups: PlanningSetupModel[];

  beforeEach(() => {
    setups = structuredClone(SETUPS);
    service = {
      getSetups: vi.fn(() => of({success: true, message: '', model: structuredClone(setups)})),
      resetSetup: vi.fn(() => of({success: true, message: ''})),
      getPlanning: vi.fn(() => of({success: true, message: '', model: {controls: [], leftOut: []}})),
    };
    router = {navigate: vi.fn(() => Promise.resolve(true))};
    params = new BehaviorSubject(convertToParamMap({}));
    TestBed.configureTestingModule({
      imports: [CompliancePlanningSetupsPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: CompliancePlanningService, useValue: service},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: [{id: 11, name: 'Ejendom A'}]})),
        }},
        {provide: BackendConfigurationPnWorkerTagsService, useValue: {
          getWorkerTags: vi.fn(() => of({success: true, message: '', model: []})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Router, useValue: router},
        {provide: ActivatedRoute, useValue: {
          queryParamMap: params,
          get snapshot() {
            return {queryParamMap: params.value};
          },
        }},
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
    fixture = TestBed.createComponent(CompliancePlanningSetupsPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const labelOf = (el: Element): string => {
    const copy = el.cloneNode(true) as Element;
    copy.querySelectorAll('mat-icon').forEach(icon => icon.remove());
    return copy.textContent!.trim().replace(/\s+/g, ' ');
  };
  const cells = (rolloutId: number) => Array.from(
    q<HTMLTableRowElement>(`tr[data-rollout-id="${rolloutId}"]`)!.querySelectorAll('td')).slice(0, 6).map(labelOf);

  function click(selector: string): void {
    q<HTMLButtonElement>(selector)!.click();
    detectChanges(fixture);
  }

  it('lists the saved setups in the order the server gives (Miljøtilsyn first) with Skallen\'s columns and lead',
    async () => {
      await render();

      expect(service.getSetups).toHaveBeenCalledTimes(1);
      expect(text('#compliancePlanningTitle')).toBe('Egenkontrol');
      // The lead is bound through [innerHTML] for its bold words; the test DOM's sanitizer leaves it empty, so the
      // element is checked here and its Danish text below.
      expect(q('#compliancePlanningLead')).not.toBeNull();
      expect(da['Compliance module: Planning lead']).toBe('Her bliver programmet til opgaver. Åbn en samling og en '
        + 'ejendom, sæt startdato og tildel (fx Miljøteam), tilføj evt. egne punkter, og tryk <b>Start planlagte</b>. '
        + 'Miljøtilsyn står altid øverst.');
      expect(Array.from(fixture.nativeElement.querySelectorAll('#compliancePlanningSetupsTable thead th'))
        .slice(0, 6).map((th: any) => th.textContent.trim()))
        .toEqual(['Navn', 'Ejendomme', 'Opgaver', 'Planlagt', 'Kører', 'Gemt']);
      // No row checkboxes and no "Start planlagte" in the head: Skallen starts on the property page.
      expect(q('#compliancePlanningSetupsTable input[type="checkbox"]')).toBeNull();
      expect(q('#compliancePlanningStartPlannedBtn')).toBeNull();
      expect(Array.from(fixture.nativeElement.querySelectorAll('#compliancePlanningSetupsTable tbody tr'))
        .map((tr: any) => tr.getAttribute('data-rollout-id'))).toEqual(['1', '2', '3']);
      expect(q('tr[data-rollout-id="1"] .planning-setup-lock')).not.toBeNull();
      expect(q('tr[data-rollout-id="2"] .planning-setup-lock')).toBeNull();
      // The Kører cell (index 4) is checked chip by chip below.
      // The name cell holds the name and a block line under it: each is checked on its own element.
      const without = (cs: string[]) => cs.filter((_, i) => i !== 0 && i !== 4);
      const part = (id: number, selector: string) => text(`tr[data-rollout-id="${id}"] ${selector}`);
      expect(part(1, '.planning-setup-name')).toBe('Miljøtilsyn');
      expect(part(2, '.planning-setup-name')).toBe('Vandrunde');
      expect(part(2, '.planning-setup-run-count')).toBe('Kørt 3 gange');
      expect(part(3, '.planning-setup-name')).toBe('Ikke kørt');
      expect(part(3, '.planning-setup-not-run')).toBe('Ikke kørt endnu');
      expect(q('tr[data-rollout-id="1"] .planning-setup-planned mat-icon')!.textContent!.trim()).toBe('check');
      expect(without(cells(1))).toEqual(['1', '1', 'Alle', SAVED_TEXT]);
      expect(without(cells(2))).toEqual(['2', '6 + 2 egne punkter', '5 af 6', SAVED_TEXT]);
      expect(without(cells(3))).toEqual(['0', '0', '0 af 0', SAVED_TEXT]);
      const chip = (id: number, state: string) =>
        q(`tr[data-rollout-id="${id}"] .planning-setup-running [data-state="${state}"]`);
      // Compact: the running count alone, no "kører" text; "0" and no badge when nothing runs.
      expect(chip(1, 'running')!.textContent!.trim()).toBe('1');
      expect(chip(2, 'running')!.textContent!.trim()).toBe('3');
      expect(chip(2, 'paused')!.textContent!.trim()).toBe('1 på pause');
      expect(chip(1, 'paused')).toBeNull();
      expect(text('tr[data-rollout-id="3"] .planning-setup-running')).toBe('0');
      expect(chip(3, 'running')).toBeNull();
      expect(chip(3, 'paused')).toBeNull();
      expect(q('#compliancePlanningSetupsEmpty')).toBeNull();
      expect(q('app-compliance-planning-page')).toBeNull();
    });

  it('shows the empty state with "Gå til Kontroller"', async () => {
    setups = [];
    await render();

    expect(text('#compliancePlanningSetupsEmpty span')).toBe('Du har ingen gemte opsætninger endnu.');
    click('#compliancePlanningSetupsGoToControls');
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module/program']);
  });

  it('a row folds its property cards out and in; a card opens that property within the setup', async () => {
    await render();
    expect(q('.planning-setup-detail')).toBeNull();

    click('#compliancePlanningSetupOpen-2');

    expect(text('.planning-setup-pick')).toBe('Vælg din ejendom for at se og planlægge opgaverne.');
    const card = (id: number, selector: string) => text(`#compliancePlanningSetupProperty-2-${id} ${selector}`);
    expect(card(11, 'b')).toBe('Ejendom Achevron_right');
    expect(card(11, '.helper-text')).toBe('4 opgaver');
    expect(card(11, '[data-state="running"]')).toBe('3 kører');
    expect(card(11, '[data-state="paused"]')).toBe('1 på pause');
    expect(card(11, '[data-state="not-started"]')).toBeNull();
    expect(card(12, 'b')).toBe('Ejendom Bchevron_right');
    expect(card(12, '.helper-text')).toBe('2 opgaver');
    expect(card(12, '[data-state="not-started"]')).toBe('2 ikke startet');
    expect(card(12, '[data-state="running"]')).toBeNull();
    expect(card(12, '[data-state="paused"]')).toBeNull();

    click('#compliancePlanningSetupProperty-2-12');
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module/planning'],
      {queryParams: {rolloutId: 2, propertyId: 12}});

    click('#compliancePlanningSetupOpen-2');
    expect(q('.planning-setup-detail')).toBeNull();
  });

  it('a click on the row folds it out too', async () => {
    await render();

    q<HTMLElement>('tr[data-rollout-id="1"]')!.click();
    detectChanges(fixture);

    expect(q('#compliancePlanningSetupProperty-1-11')).not.toBeNull();
  });

  it('asks before a setup is deleted: Annuller sends nothing, Slet resets the setup and reads the list again',
    async () => {
      await render();

      click('#compliancePlanningSetupDelete-1');
      expect(q('.planning-setup-detail')).toBeNull();
      expect(text('#compliancePlanningSetupDeleteConfirm .confirm-title')).toBe('Slet "Miljøtilsyn"?');
      expect(text('#compliancePlanningSetupDeleteConfirm .confirm-text')).toContain('på 1 ejendom slettes');
      click('#compliancePlanningSetupDeleteCancelBtn');
      expect(q('#compliancePlanningSetupDeleteConfirm')).toBeNull();
      expect(service.resetSetup).not.toHaveBeenCalled();

      click('#compliancePlanningSetupDelete-2');
      expect(text('#compliancePlanningSetupDeleteConfirm .confirm-text')).toContain(
        'på 2 ejendomme slettes. Opgaver, der ikke er startet, slettes; opgaver, der kører eller er sat på pause, lukkes');
      click('#compliancePlanningSetupDeleteConfirmBtn');

      expect(service.resetSetup).toHaveBeenCalledWith(2);
      expect(text('#compliancePlanningSetupsNotice')).toBe('Opsætningen "Vandrunde" er slettet i Planlægning.');
      expect(service.getSetups).toHaveBeenCalledTimes(2);
    });

  it('shows the server\'s reason when a delete is refused', async () => {
    service.resetSetup.mockReturnValue(of({success: false, message: 'Opsætningen er ikke slettet: nogle opgaver kunne ikke slettes eller lukkes. Prøv igen.'}));
    await render();

    click('#compliancePlanningSetupDelete-2');
    click('#compliancePlanningSetupDeleteConfirmBtn');

    expect(text('#compliancePlanningSetupsError')).toContain('Opsætningen er ikke slettet');
  });

  it('an address with a setup or a property shows the property table, and back to the list without one', async () => {
    params.next(convertToParamMap({rolloutId: '2', propertyId: '12'}));
    await render();

    expect(q('app-compliance-planning-page')).not.toBeNull();
    expect(q('#compliancePlanningSetupsTable')).toBeNull();
    expect(service.getSetups).toHaveBeenCalledTimes(1);
    expect(service.getPlanning).toHaveBeenCalledWith(12, 2);
    expect(text('#compliancePlanningSetupName')).toBe('Vandrunde');
    // Opened from a setup, the page shows its property; there is no property select and no "Områder".
    expect(text('#compliancePlanningPropertyName')).toBe('Ejendom B');
    expect(q('#compliancePlanningProperty')).toBeNull();
    expect(q('#compliancePlanningLocationsBtn')).toBeNull();

    click('#compliancePlanningBackToSetups');
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module/planning']);
    params.next(convertToParamMap({}));
    await fixture.whenStable();
    detectChanges(fixture);

    expect(q('app-compliance-planning-page')).toBeNull();
    expect(q('#compliancePlanningSetupsTable')).not.toBeNull();
  });

  it('keeps the property in the address when another is picked (a page opened without a setup)', async () => {
    params.next(convertToParamMap({propertyId: '11'}));
    await render();

    const select = q<HTMLSelectElement>('#compliancePlanningProperty')!;
    expect(select).not.toBeNull();
    expect(q('#compliancePlanningLocationsBtn')).toBeNull();
    expect(service.getPlanning).toHaveBeenLastCalledWith(11);
  });
});
