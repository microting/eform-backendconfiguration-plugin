import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap, ParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {BehaviorSubject, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService} from '../../../../services';
import {PlanningSetupModel} from '../../models/compliance-planning.models';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {CompliancePlanningSetupsPageComponent, statusChips} from './planning-setups-page.component';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';

// A pinned instant (UTC, as the server stores it); the expected text is built with local getters, so the spec holds in any zone.
const SAVED_AT = '2026-12-28T10:15:00';
const SAVED_DATE = new Date(`${SAVED_AT}Z`);
const SAVED_TEXT = `${SAVED_DATE.getDate()}. dec. 2026 kl. ${String(SAVED_DATE.getHours()).padStart(2, '0')}.`
  + String(SAVED_DATE.getMinutes()).padStart(2, '0');

function setup(rolloutId: number, name: string, extra: Partial<PlanningSetupModel> = {}): PlanningSetupModel {
  return {
    rolloutId, name, controlSetId: rolloutId * 10, isMiljoetilsyn: false, controlRemoved: false,
    properties: [{propertyId: 11, propertyName: 'Ejendom A'}, {propertyId: 12, propertyName: 'Ejendom B'}],
    taskCount: 2, ownPointsCount: 0, notStartedCount: 2, plannedCount: 2, runningCount: 0, pausedCount: 0,
    runCount: 1, savedAt: SAVED_AT, ...extra,
  };
}

const SETUPS: PlanningSetupModel[] = [
  setup(1, 'Miljøtilsyn', {isMiljoetilsyn: true, taskCount: 1, properties: [{propertyId: 11, propertyName: 'Ejendom A'}]}),
  setup(2, 'Vandrunde', {runningCount: 3, pausedCount: 1, notStartedCount: 2, ownPointsCount: 2}),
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
      startPlanned: vi.fn(() => of({success: true, message: '', model: {started: 3, notPlanned: 1, failures: ['Ejendom A: Vand: Startdatoen er passeret']}})),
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
  const cells = (rolloutId: number) => Array.from(
    q<HTMLTableRowElement>(`tr[data-rollout-id="${rolloutId}"]`)!.querySelectorAll('td')).slice(1, 6)
    .map(td => td.textContent!.trim().replace(/\s+/g, ' '));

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
        .slice(1, 6).map((th: any) => th.textContent.trim()))
        .toEqual(['Opsætning', 'Ejendomme', 'Opgaver', 'Status', 'Senest gemt']);
      expect(Array.from(fixture.nativeElement.querySelectorAll('#compliancePlanningSetupsTable tbody tr'))
        .map((tr: any) => tr.getAttribute('data-rollout-id'))).toEqual(['1', '2']);
      expect(q('tr[data-rollout-id="1"] .planning-setup-lock')).not.toBeNull();
      expect(q('tr[data-rollout-id="2"] .planning-setup-lock')).toBeNull();
      expect(cells(1)).toEqual(['Miljøtilsynlock', '1', '1 + 0 egne punkter', 'Ikke startet', SAVED_TEXT]);
      expect(cells(2)).toEqual(['Vandrunde', '2', '2 + 2 egne punkter', '3 kører1 på pause2 ikke startet', SAVED_TEXT]);
      expect(Array.from(fixture.nativeElement.querySelectorAll('tr[data-rollout-id="2"] .badge'))
        .map((b: any) => [b.textContent.trim(), b.className])).toEqual([
        ['3 kører', 'badge badge-success'], ['1 på pause', 'badge badge-warning'], ['2 ikke startet', 'badge badge-neutral']]);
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

  it('opens a setup on its first property', async () => {
    await render();

    click('#compliancePlanningSetupOpen-2');

    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module/planning'],
      {queryParams: {rolloutId: 2, propertyId: 11}});
  });

  it('"Start planlagte" is off until a setup is ticked, starts the ticked ones and reports the outcome', async () => {
    await render();
    expect(q<HTMLButtonElement>('#compliancePlanningStartPlannedBtn')!.disabled).toBe(true);

    click('#compliancePlanningSetupSelect-2');
    expect(q<HTMLButtonElement>('#compliancePlanningStartPlannedBtn')!.disabled).toBe(false);
    click('#compliancePlanningStartPlannedBtn');

    expect(service.startPlanned).toHaveBeenCalledWith([2]);
    expect(Array.from(fixture.nativeElement.querySelectorAll('#compliancePlanningSetupsNotice div'))
      .map((d: any) => d.textContent.trim())).toEqual(['3 opgaver er startet.', '1 uden medarbejdergruppe er ikke startet.']);
    expect(text('#compliancePlanningSetupsFailures')).toBe('Ejendom A: Vand: Startdatoen er passeret');
    expect(service.getSetups).toHaveBeenCalledTimes(2);
    expect(q<HTMLButtonElement>('#compliancePlanningStartPlannedBtn')!.disabled).toBe(true);
  });

  it('the header box ticks every setup', async () => {
    await render();

    click('#compliancePlanningSetupsSelectAll');
    click('#compliancePlanningStartPlannedBtn');

    expect(service.startPlanned).toHaveBeenCalledWith([1, 2]);
  });

  it('asks before a setup is deleted: Annuller sends nothing, Slet resets the setup and reads the list again',
    async () => {
      await render();

      click('#compliancePlanningSetupDelete-1');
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
    expect(Array.from(fixture.nativeElement.querySelectorAll('#compliancePlanningProperty option'))
      .map((o: any) => o.textContent.trim())).toEqual(['Ejendom A', 'Ejendom B']);

    click('#compliancePlanningBackToSetups');
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module/planning']);
    params.next(convertToParamMap({}));
    await fixture.whenStable();
    detectChanges(fixture);

    expect(q('app-compliance-planning-page')).toBeNull();
    expect(q('#compliancePlanningSetupsTable')).not.toBeNull();
  });

  it('keeps the setup in the address when another of its properties is picked', async () => {
    params.next(convertToParamMap({rolloutId: '2', propertyId: '11'}));
    await render();

    const select = q<HTMLSelectElement>('#compliancePlanningProperty')!;
    select.value = select.options[1].value;
    select.dispatchEvent(new Event('change'));
    detectChanges(fixture);

    expect(service.getPlanning).toHaveBeenLastCalledWith(12, 2);
    expect(router.navigate).toHaveBeenLastCalledWith([], {queryParams: {propertyId: 12, rolloutId: 2}, replaceUrl: true});
  });

  it('"Områder" from a setup keeps the setup in the address, so back returns to it', async () => {
    params.next(convertToParamMap({rolloutId: '2', propertyId: '11'}));
    await render();

    q<HTMLButtonElement>('#compliancePlanningLocationsBtn')!.click();
    await fixture.whenStable();

    expect(router.navigate).toHaveBeenCalledWith([], {queryParams: {propertyId: 11, rolloutId: 2}, replaceUrl: true});
    expect(router.navigate).toHaveBeenLastCalledWith([COMPLIANCE_MODULE_URL, 'properties', 11],
      {queryParams: {tab: 'areas', places: 'edit'}});
  });

  it('statusChips: "Ingen opgaver" for a setup without live controls', () => {
    expect(statusChips(setup(3, 'Tom', {notStartedCount: 0}))).toEqual(
      [{key: 'Compliance setups: No controls', n: 0, badge: 'badge-neutral'}]);
  });
});
