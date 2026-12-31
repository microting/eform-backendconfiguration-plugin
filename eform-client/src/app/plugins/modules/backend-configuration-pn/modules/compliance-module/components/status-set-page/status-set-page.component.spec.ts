import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap, provideRouter} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ControlRoundsModel,
  ControlStatusNumbers,
  ControlStatusSetModel,
} from '../../models/compliance-status.models';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {ComplianceOfficeRegistrationDialogComponent} from '../office-registration-dialog/office-registration-dialog.component';
import {ComplianceStatusSetPageComponent, summarizeAreas} from './status-set-page.component';

function numbers(extra: Partial<ControlStatusNumbers> = {}): ControlStatusNumbers {
  return {done: 0, due: 0, percent: null, notDone: 0, openFollowUps: 0, controlPoints: 0, ...extra};
}

const SET: ControlStatusSetModel = {
  setId: 1, name: 'Miljøtilsyn', isLocked: true, propertyCount: 2,
  numbers: numbers({done: 380, due: 392, percent: 97, notDone: 10, openFollowUps: 26, controlPoints: 40}),
  properties: [
    {
      id: 11, name: 'Ejendom A', chr: '12345', numbers: numbers({done: 5, due: 7, percent: 71}),
      groups: [{
        folderId: 3, name: 'Kontrolplan', numbers: numbers({done: 5, due: 7, percent: 71}),
        areas: [{propertyLocationId: 5, name: 'Tank 2', missing: false, numbers: numbers({done: 5, due: 7, percent: 71}), controls: []},
          {propertyLocationId: null, name: 'Stald', missing: true, numbers: numbers(), controls: []}],
        controls: [{linkId: 21, name: 'Gyllebeholder – Tank 2', stateText: 'Kører',
          numbers: numbers({done: 5, due: 7, percent: 71, notDone: 2, openFollowUps: 1})}],
      }],
    },
    {
      id: 12, name: 'Ejendom B', chr: null, numbers: numbers({done: 3, due: 3, percent: 100}),
      groups: [{
        folderId: 3, name: 'Kontrolplan', numbers: numbers({done: 3, due: 3, percent: 100}), controls: [],
        areas: [{propertyLocationId: 6, name: 'Tank 2', missing: false, numbers: numbers({done: 3, due: 3, percent: 100}), controls: []}],
      }],
    },
  ],
};

const ROUNDS: ControlRoundsModel = {
  linkId: 21, controlName: 'Gyllebeholder – Tank 2', propertyName: 'Ejendom A', subControls: [], rounds: [],
};

describe('summarizeAreas', () => {
  it('sums a group over the properties, and its areas by name, leaving out a missing area', () => {
    expect(summarizeAreas(SET)).toEqual([{
      name: 'Kontrolplan', done: 8, due: 10, percent: 80, areas: [{name: 'Tank 2', percent: 80}],
    }]);
    expect(summarizeAreas(null)).toEqual([]);
  });

  it('has no percentage while nothing has fallen due', () => {
    const set = structuredClone(SET);
    set.properties[0].groups[0].numbers = numbers();
    set.properties[1].groups[0].numbers = numbers();
    expect(summarizeAreas(set)[0].percent).toBeNull();
  });
});

describe('ComplianceStatusSetPageComponent', () => {
  let fixture: ComponentFixture<ComplianceStatusSetPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let navigate: ReturnType<typeof vi.fn>;
  // What the route carries; a test sets it before render() (the module is already built by then, so no overrideProvider).
  let route: {setId: string; query: Record<string, string>};

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 20, 10, 0, 0));
    route = {setId: '1', query: {}};
    service = {
      getSet: vi.fn(() => of({success: true, message: '', model: structuredClone(SET)})),
      getRounds: vi.fn(() => of({success: true, message: '', model: structuredClone(ROUNDS)})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceStatusSetPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ActivatedRoute, useValue: {
          snapshot: {
            get paramMap() { return convertToParamMap({setId: route.setId}); },
            get queryParamMap() { return convertToParamMap(route.query); },
          },
        }},
        {provide: ComplianceStatusService, useValue: service},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true) as never;
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceStatusSetPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = <T extends HTMLElement>(selector: string): T[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const clean = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  /** The text of an element without its mat-icon ligatures: Angular drops the whitespace between icon and label. */
  const label = (el: Element | null) => {
    if (!el) {
      return null;
    }
    const copy = el.cloneNode(true) as Element;
    copy.querySelectorAll('mat-icon').forEach(icon => icon.remove());
    return clean(copy);
  };
  const icon = (selector: string) => clean(q(`${selector} mat-icon`));

  async function change(selector: string, value: string): Promise<void> {
    const el = q<HTMLSelectElement>(selector)!;
    el.value = value;
    el.dispatchEvent(new Event('change'));
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  it('goes back to the list for an id that is not a set id, without reading', async () => {
    route.setId = 'abc';
    await render();

    expect(navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module/status']);
    expect(service.getSet).not.toHaveBeenCalled();
  });

  it('keeps the preset in the URL when "Valgfri periode" is chosen, reading nothing; "Pick a period" while it is empty',
    async () => {
      route.query = {preset: 'custom'};
      await render();
      expect(service.getSet).not.toHaveBeenCalled();
      expect(clean(q('#complianceStatusPickPeriod'))).toBe('Vælg en gyldig periode');
      expect(q('#complianceStatusKpis')).toBeNull();

      await change('#complianceStatusPeriod', 'ytd');
      expect(service.getSet).toHaveBeenCalledTimes(1);
      expect(q('#complianceStatusPickPeriod')).toBeNull();
      const calls = service.getSet.mock.calls.length;

      await change('#complianceStatusPeriod', 'custom');
      expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({
        queryParams: {preset: 'custom', from: '2026-01-01', to: '2026-12-20'}, replaceUrl: true,
      }));
      expect(service.getSet).toHaveBeenCalledTimes(calls);
      expect(q('#complianceStatusBack')!.getAttribute('href')).toContain('preset=custom');
    });

  it('reads the set for the period and shows the back link, the name, the period and the four KPI tiles', async () => {
    await render();

    expect(service.getSet).toHaveBeenCalledWith(1, '2026-01-01', '2026-12-20');
    expect(icon('#complianceStatusBack')).toBe('arrow_back');
    expect(label(q('#complianceStatusBack'))).toBe('Alle kontroller');
    expect(q('#complianceStatusBack')!.getAttribute('href')).toContain('/plugins/backend-configuration-pn/compliance-module/status');
    expect(icon('#complianceStatusSetName')).toBe('lock');
    expect(label(q('#complianceStatusSetName'))).toBe('Miljøtilsyn');
    expect(q('#complianceModuleTab-status')!.classList.contains('mdc-tab--active')).toBe(true);
    expect(clean(q('label[for="complianceStatusPeriod"]'))).toBe('Periode');

    expect(clean(q('#complianceStatusKpiPercent'))).toBe('97 %');
    expect(clean(q('#complianceStatusKpiDone'))).toBe('380');
    expect(clean(q('#complianceStatusKpiNotDone'))).toBe('10');
    expect(clean(q('#complianceStatusKpiFollowUps'))).toBe('26');
    expect(all('#complianceStatusKpis > div span').map(clean))
      .toEqual(['udført', 'kontroller udført', 'mangler (ikke udført)', 'åbne opfølgninger']);
  });

  it('shows one summary card per control area and the tree with its fold buttons and legend', async () => {
    await render();

    // Each card is its name, its percentage and its areas, each in its own element.
    const cards = all('#complianceStatusAreas .status-area-card');
    expect(cards.map(c => clean(c.querySelector('.status-area-card__name')))).toEqual(['Kontrolplan']);
    expect(cards.map(c => clean(c.querySelector('.status-area-card__figure b')))).toEqual(['80 %']);
    expect(cards.map(c => clean(c.querySelector('.status-area-card__areas')))).toEqual(['Tank 2 80 %']);
    expect(all('#complianceStatusTable tr[data-level="property"]').map(r => clean(r.querySelector('.status-name'))))
      .toEqual(['Ejendom A · CHR 12345', 'Ejendom B']);
    expect(icon('#complianceStatusExpandAll')).toBe('unfold_more');
    expect(label(q('#complianceStatusExpandAll'))).toBe('Fold alle ud');
    expect(icon('#complianceStatusCollapseAll')).toBe('unfold_less');
    expect(label(q('#complianceStatusCollapseAll'))).toBe('Fold alle sammen');
    expect(all('#complianceStatusLegend > span').length).toBe(3);

    q<HTMLButtonElement>('#complianceStatusCollapseAll')!.click();
    detectChanges(fixture);
    expect(all('#complianceStatusTable tr[data-level="group"]')).toEqual([]);
    q<HTMLButtonElement>('#complianceStatusExpandAll')!.click();
    detectChanges(fixture);
    expect(all('#complianceStatusTable tr[data-level="group"]').length).toBe(2);
  });

  it('reads the period from the query, and puts a new period in the URL and reloads the set', async () => {
    route.query = {preset: 'lastYear', from: '2025-01-01', to: '2025-12-31'};
    await render();
    expect(service.getSet).toHaveBeenLastCalledWith(1, '2025-01-01', '2025-12-31');
    expect(q<HTMLSelectElement>('#complianceStatusPeriod')!.value).toBe('lastYear');

    await change('#complianceStatusPeriod', 'thisYear');
    expect(service.getSet).toHaveBeenLastCalledWith(1, '2026-01-01', '2026-12-31');
    expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({
      queryParams: {preset: 'thisYear', from: '2026-01-01', to: '2026-12-31'}, replaceUrl: true,
    }));
    expect(q('#complianceStatusBack')!.getAttribute('href')).toContain('preset=thisYear');
  });

  it('opens the rounds of a control in the side panel for the chosen period', async () => {
    await render();

    q<HTMLButtonElement>('#complianceStatusDone-21')!.click();
    detectChanges(fixture);
    expect(service.getRounds).toHaveBeenCalledWith(21, '2026-01-01', '2026-12-20');
    expect(clean(q('#complianceStatusRoundsPanel'))).toContain('Gyllebeholder – Tank 2');

    // Another period reloads the set and closes the panel: its rounds belong to the old period.
    await change('#complianceStatusPeriod', 'lastYear');
    expect(service.getSet).toHaveBeenLastCalledWith(1, '2025-01-01', '2025-12-31');
    expect(q('#complianceStatusRoundsPanel')).toBeNull();
  });

  it('opens Udfør fra kontoret from a round\'s red chip, then reloads the set and the panel and shows the follow-ups and warnings',
    async () => {
      const round = {
        complianceId: 501, date: '2026-12-06', due: true, done: false, doneDate: null, workerInitials: null,
        registeredByOffice: false, registeredByName: null, deviations: [], remindOn: null, canRegister: true,
      };
      service.getRounds.mockReturnValue(of({success: true, message: '', model: {...structuredClone(ROUNDS), rounds: [round]}}));
      let dialogResult: unknown;
      const dialog = {open: vi.spyOn(TestBed.inject(MatDialog), 'open')
        .mockImplementation(() => ({afterClosed: () => of(dialogResult)}) as never)};
      await render();
      q<HTMLButtonElement>('#complianceStatusDone-21')!.click();
      detectChanges(fixture);

      // Annuller: nothing is reloaded.
      dialogResult = undefined;
      q<HTMLButtonElement>('#complianceStatusRegister-501')!.click();
      detectChanges(fixture);
      expect(dialog.open).toHaveBeenCalledWith(ComplianceOfficeRegistrationDialogComponent,
        expect.objectContaining({data: {complianceId: 501}}));
      expect(service.getSet).toHaveBeenCalledTimes(1);
      expect(service.getRounds).toHaveBeenCalledTimes(1);
      expect(q('#complianceStatusRegistered')).toBeNull();

      dialogResult = {
        caseId: 9001, followUpTaskIds: [41], alreadyRegistered: false,
        warnings: ['Opfølgningen kunne ikke oprettes – den oprettes ved næste forsøg'],
      };
      q<HTMLButtonElement>('#complianceStatusRegister-501')!.click();
      detectChanges(fixture);
      expect(service.getSet).toHaveBeenCalledTimes(2);
      expect(service.getSet).toHaveBeenLastCalledWith(1, '2026-01-01', '2026-12-20');
      expect(service.getRounds).toHaveBeenCalledTimes(2);
      expect(service.getRounds).toHaveBeenLastCalledWith(21, '2026-01-01', '2026-12-20');
      expect(q('#complianceStatusRoundsPanel')).not.toBeNull();
      expect(clean(q('#complianceStatusRegistered'))).toBe('#41 Åbn i Adhoc');
      expect(q('#complianceStatusRegisteredAdhoc-41')).not.toBeNull();
      expect(all('.complianceStatusRegisteredWarning').map(clean))
        .toEqual(['Opfølgningen kunne ikke oprettes – den oprettes ved næste forsøg']);

      // Closing the panel takes the notice with it.
      q<HTMLButtonElement>('#complianceStatusPanelClose')!.click();
      detectChanges(fixture);
      expect(q('#complianceStatusRegistered')).toBeNull();
      expect(q('.complianceStatusRegisteredWarning')).toBeNull();
    });
});
