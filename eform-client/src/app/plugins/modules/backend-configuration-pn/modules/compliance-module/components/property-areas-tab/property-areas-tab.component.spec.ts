import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {EMPTY, NEVER, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {LocationModule, PropertyLocationKind, PropertyLocationModel} from '../../models/compliance-locations.models';
import {MiljoetilsynTank} from '../../models/compliance-miljoetilsyn.models';
import {PropertyCardClosedAreaModel} from '../../models/compliance-property-card.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {CompliancePropertyCardService} from '../../services/compliance-property-card.service';
import {ComplianceTankCloseDialogComponent} from '../miljoetilsyn-setup-page/tank-close-dialog/tank-close-dialog.component';
import {
  CompliancePropertyAreasTabComponent,
  appCell,
  closedRows,
  standardModules,
} from './property-areas-tab.component';

const C = LocationModule.Compliance;
const T = LocationModule.TailBite;
const K = LocationModule.Chemicals;

function area(id: number, name: string, extra: Partial<PropertyLocationModel> = {}): PropertyLocationModel {
  return {id, parentId: null, kind: PropertyLocationKind.Stable, name, sortOrder: 1, areaTypeId: null, modules: [C],
    allowedModules: [C], liveControlCount: 0, children: [], ...extra};
}

const TREE: PropertyLocationModel[] = [
  area(1, 'Farestald 1', {areaTypeId: 7, modules: [C, T], allowedModules: [C, T], children: [
    area(2, 'Sektion A', {parentId: 1, kind: PropertyLocationKind.Room, liveControlCount: 3}),
  ]}),
  area(3, 'Kontor', {kind: PropertyLocationKind.Room}),
  area(4, 'Gyllebeholder 1', {kind: PropertyLocationKind.Outdoor}),
];

const TYPES: AreaTypeModel[] = [
  {id: 7, name: 'Farestald', kind: PropertyLocationKind.Stable, color: '#d04d4d', sortOrder: 1, modules: [C],
    closedAt: null, propertyCount: 1},
];

function tank(id: number, name: string, extra: Partial<MiljoetilsynTank> = {}): MiljoetilsynTank {
  return {id, name, isOpen: true, hasAlarm: false, closedAt: null, closedReason: null, hasHadControl: false, ...extra};
}

function closedArea(id: number, extra: Partial<PropertyCardClosedAreaModel> = {}): PropertyCardClosedAreaModel {
  return {id, parentId: null, name: `Lukket ${id}`, kind: PropertyLocationKind.Stable, areaTypeId: null,
    closedAt: '2026-12-20T10:00:00Z', reopenBlockedBy: null, ...extra};
}

const ok = <T>(model?: T) => of({success: true, message: '', model});

describe('property areas tab helpers', () => {
  it('closedRows indents an area under the closed area above it only', () => {
    const rows = closedRows([closedArea(1), closedArea(2, {parentId: 1}), closedArea(3, {parentId: 2}),
      closedArea(4, {parentId: 99})]);
    expect(rows.map(r => r.depth)).toEqual([0, 1, 2, 0]);
  });

  it('appCell shows Halebid as "–" outside Stalde unless used, and disables what the server refuses', () => {
    expect(appCell(area(1, 'a', {kind: PropertyLocationKind.Room}), T).shown).toBe(false);
    expect(appCell(area(1, 'a', {kind: PropertyLocationKind.Room, modules: [C, T], allowedModules: [C, T]}), T).shown)
      .toBe(true);
    expect(appCell(area(1, 'a'), T)).toEqual({module: T, shown: true, checked: false, disabled: true});
    expect(appCell(area(1, 'a'), C)).toEqual({module: C, shown: true, checked: true, disabled: true});
    expect(appCell(area(1, 'a', {modules: [C, T], allowedModules: [C, T]}), C).disabled).toBe(false);
  });

  it('standardModules is the type\'s defaults on the apps the area may use, keeping its other modules', () => {
    const type = TYPES[0];
    expect(standardModules(area(1, 'a', {modules: [C]}), type)).toBeNull();
    expect(standardModules(area(1, 'a', {modules: [C], allowedModules: [C, T]}), {...type, modules: [C, T]}))
      .toEqual([C, T]);
    expect(standardModules(area(1, 'a', {modules: [C, T, K], allowedModules: [C, T, K]}), type)).toEqual([C, K]);
    // A default the area cannot have (Halebid not set up) is no deviation.
    expect(standardModules(area(1, 'a', {modules: [C]}), {...type, modules: [C, T]})).toBeNull();
    expect(standardModules(area(1, 'a'), undefined)).toBeNull();
  });
});

describe('CompliancePropertyAreasTabComponent', () => {
  let fixture: ComponentFixture<CompliancePropertyAreasTabComponent>;
  let locations: Record<string, ReturnType<typeof vi.fn>>;
  let card: Record<string, ReturnType<typeof vi.fn>>;
  let types: Record<string, ReturnType<typeof vi.fn>>;
  let miljoetilsyn: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};
  let closed: PropertyCardClosedAreaModel[];
  let tanks: MiljoetilsynTank[];
  let published: boolean;

  beforeEach(() => {
    closed = [];
    tanks = [];
    published = false;
    locations = {
      getTree: vi.fn(() => ok(structuredClone(TREE))),
      create: vi.fn(() => ok(9)),
      update: vi.fn(() => ok()),
      setModules: vi.fn(() => ok()),
      setModuleOnMany: vi.fn(() => ok({changed: [3], unchanged: [], refused: [
        {locationId: 1, reason: 'SharedLocationModuleInUse', message: 'Bruges af Halebid'},
      ]})),
      getTankNames: vi.fn(() => ok(['Beholder nord', 'Beholder syd'])),
      importTanks: vi.fn(() => ok(1)),
    };
    card = {
      closedAreas: vi.fn(() => ok(structuredClone(closed))),
      close: vi.fn(() => ok()),
      reopen: vi.fn(() => ok()),
    };
    types = {
      list: vi.fn(() => ok(structuredClone(TYPES))),
      setLocationType: vi.fn(() => ok()),
    };
    miljoetilsyn = {
      properties: vi.fn(() => ok({setPublished: published, items: []})),
      setup: vi.fn(() => ok({groups: [], properties: [{propertyId: 11, name: 'Kortgården', elementIds: [],
        tanks: structuredClone(tanks), oldTanks: []}]})),
      createTank: vi.fn(() => ok(10)),
      updateTank: vi.fn(() => ok()),
      closeTank: vi.fn(() => ok()),
      reopenTank: vi.fn(() => ok()),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of({reason: 'Revet ned'})}))};
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [CompliancePropertyAreasTabComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceLocationsService, useValue: locations},
        {provide: CompliancePropertyCardService, useValue: card},
        {provide: ComplianceMiljoetilsynService, useValue: miljoetilsyn},
        {provide: MatDialog, useValue: dialog},
        {provide: Router, useValue: router},
      ],
    });
    // The component provides its own ComplianceAreaTypesService.
    TestBed.overrideComponent(CompliancePropertyAreasTabComponent, {
      set: {providers: [{provide: ComplianceAreaTypesService, useValue: types}]},
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  async function render(): Promise<HTMLElement> {
    fixture = TestBed.createComponent(CompliancePropertyAreasTabComponent);
    fixture.componentRef.setInput('propertyId', 11);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
    return fixture.nativeElement as HTMLElement;
  }

  function el$<T extends HTMLElement>(el: HTMLElement, selector: string): T {
    const target = el.querySelector<T>(selector);
    expect(target, selector).not.toBeNull();
    return target!;
  }

  function click(el: HTMLElement, selector: string): void {
    el$(el, selector).click();
    detectChanges(fixture);
  }

  function change(el: HTMLElement, selector: string, value: string | boolean): void {
    const input = el$<HTMLInputElement>(el, selector);
    if (typeof value === 'boolean') {
      input.checked = value;
    } else {
      input.value = value;
    }
    input.dispatchEvent(new Event('change'));
    detectChanges(fixture);
  }

  function text(el: HTMLElement, selector: string): string {
    return el.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  }

  it('shows Skallen\'s columns: Område, Betegnelse, Kategori, Compliance, Halebid, and Afslut per row', async () => {
    const el = await render();

    expect(Array.from(el.querySelectorAll('#compliancePropertyCardAreasTable thead th')).map(th => th.textContent?.trim()))
      .toEqual(['', 'Område', 'Betegnelse', 'Kategori', da['Tail biting: module Compliance'],
        da['Tail biting: module Tail biting'], '', '']);
    const rows = Array.from(el.querySelectorAll<HTMLElement>('#compliancePropertyCardAreasTable tbody tr'));
    expect(rows.map(r => [r.dataset['locationId'], r.dataset['depth']]))
      .toEqual([['1', '0'], ['2', '1'], ['3', '0'], ['4', '0']]);
    expect(el$<HTMLSelectElement>(rows[0], '.location-type').selectedOptions[0].textContent?.trim()).toBe('Farestald');
    expect(el$<HTMLInputElement>(rows[0], '.location-name').value).toBe('Farestald 1');
    expect(text(rows[0], '.location-kind')).toBe('Stald');
    expect(el$<HTMLInputElement>(rows[0], `#compliancePropertyAreasModule-1-${T}`).checked).toBe(true);
    // Halebid is "–" outside Stalde.
    expect(rows[2].querySelector(`#compliancePropertyAreasModule-3-${T}`)).toBeNull();
    expect(text(rows[2], `.location-module[data-module="${T}"]`)).toBe('–');
    expect(rows.every(r => r.querySelector('[id^="compliancePropertyCardClose-"]'))).toBe(true);
    expect(el.querySelector('#compliancePropertyCardEditPlacesToggle')).toBeNull();
    expect(miljoetilsyn.setup).not.toHaveBeenCalled();
    expect(el.querySelector('#compliancePropertyAreasAddTankBtn')).toBeNull();
  });

  it('marks "afviger" and "Brug standard" writes the type\'s defaults', async () => {
    const el = await render();

    expect(text(el, '#compliancePropertyAreasDiffers-1')).toBe('afviger');
    expect(el.querySelector('#compliancePropertyAreasDiffers-3')).toBeNull();
    click(el, '#compliancePropertyAreasUseStandard-1');
    expect(locations.setModules).toHaveBeenCalledWith(1, [C]);
  });

  it('a box sets the area\'s modules; a refusal puts it back and shows why', async () => {
    locations.setModules.mockReturnValueOnce(of({success: false, message: 'Modulet bruger stadig området'}));
    const el = await render();

    change(el, `#compliancePropertyAreasModule-1-${T}`, false);
    expect(locations.setModules).toHaveBeenCalledWith(1, [C]);
    expect(el$<HTMLInputElement>(el, `#compliancePropertyAreasModule-1-${T}`).checked).toBe(true);
    expect(text(el, '#compliancePropertyCardAreasError')).toBe('Modulet bruger stadig området');
  });

  it('Betegnelse renames the area through the shared areas, and Område sets its type', async () => {
    const changed = vi.fn();
    const el = await render();
    fixture.componentInstance.changed.subscribe(changed);

    change(el, '#compliancePropertyAreasName-3', ' Kontor øst ');
    expect(locations.update).toHaveBeenCalledWith(3, {parentId: null, name: 'Kontor øst', sortOrder: 1});
    change(el, '#compliancePropertyAreasName-3', 'Kontor');
    expect(locations.update).toHaveBeenCalledTimes(1);
    change(el, '#compliancePropertyAreasType-1', '');
    expect(types.setLocationType).toHaveBeenCalledWith(1, null);
    expect(changed).toHaveBeenCalledTimes(2);
  });

  it('"N valgt · Bruges i: + / −" calls the bulk endpoint and names the refused ones', async () => {
    const el = await render();

    click(el, '#compliancePropertyCardSelect-1');
    click(el, '#compliancePropertyCardSelect-3');
    expect(text(el, '#compliancePropertyCardSelectedCount')).toContain('2 valgt');
    click(el, `#compliancePropertyCardAddModule-${T}`);

    expect(locations.setModuleOnMany).toHaveBeenCalledWith(11, {locationIds: [1, 3], module: T, enabled: true});
    expect(text(el, '#compliancePropertyCardRefused')).toContain('Farestald 1: Bruges af Halebid');
  });

  it('"+ Nyt område" with a type suggests the next Betegnelse and creates from the type', async () => {
    const el = await render();

    click(el, '#compliancePropertyAreasNewBtn');
    change(el, '#compliancePropertyAreasNewType', '7');
    await fixture.whenStable();
    detectChanges(fixture);
    expect(el$<HTMLInputElement>(el, '#compliancePropertyAreasNewName').value).toBe('Farestald 2');
    click(el, '#compliancePropertyAreasNewSaveBtn');

    expect(locations.create).toHaveBeenCalledWith(11,
      {parentId: null, kind: PropertyLocationKind.Stable, name: 'Farestald 2', areaTypeId: 7});
    expect(el.querySelector('#compliancePropertyAreasNewBar')).toBeNull();
  });

  it('"+ Nyt område" without a type, under another area, takes the chosen kind', async () => {
    const el = await render();

    click(el, '#compliancePropertyAreasNewBtn');
    change(el, '#compliancePropertyAreasNewParent', '1');
    fixture.componentInstance.newKind = PropertyLocationKind.Room;
    fixture.componentInstance.newName = 'Sektion B';
    detectChanges(fixture);
    click(el, '#compliancePropertyAreasNewSaveBtn');

    expect(locations.create).toHaveBeenCalledWith(11, {parentId: 1, kind: PropertyLocationKind.Room, name: 'Sektion B'});
  });

  it('"Hent gyllebeholdere" imports the chosen old tanks as outdoor areas', async () => {
    const el = await render();

    click(el, '#compliancePropertyAreasOldTanksBtn');
    click(el, '#compliancePropertyAreasOldTank-1');
    click(el, '#compliancePropertyAreasOldTanksImportBtn');

    expect(locations.importTanks).toHaveBeenCalledWith(11, ['Beholder syd']);
    expect(el.querySelector('#compliancePropertyAreasOldTanks')).toBeNull();
  });

  it('"Afslut" on an area with live controls below asks first, then closes them with it', async () => {
    const el = await render();

    click(el, '#compliancePropertyCardClose-1');
    expect(card.close).not.toHaveBeenCalled();
    expect(text(el, '#compliancePropertyCardCloseConfirm')).toContain('Farestald 1 har 3 aktive kontroller');

    click(el, '#compliancePropertyCardCloseConfirmBtn');
    expect(card.close).toHaveBeenCalledWith(1, true);
  });

  it('"Afslut" asks when the refused close finds controls the tree did not show', async () => {
    card.close.mockReturnValueOnce(EMPTY);
    const el = await render();
    const withControls = structuredClone(TREE);
    withControls[1].liveControlCount = 2;
    locations.getTree.mockReturnValue(ok(withControls));

    click(el, '#compliancePropertyCardClose-3');
    expect(card.close).toHaveBeenCalledWith(3, false);
    expect(text(el, '#compliancePropertyCardCloseConfirm')).toContain('Kontor har 2 aktive kontroller');
    expect(el.querySelector('#compliancePropertyCardAreasError')).toBeNull();
  });

  it('a refused close without controls shows the failure, not the question', async () => {
    card.close.mockReturnValueOnce(throwError(() => ({success: false, message: 'Der er et åbent udbrud'})));
    const el = await render();

    click(el, '#compliancePropertyCardClose-3');
    expect(el.querySelector('#compliancePropertyCardCloseConfirm')).toBeNull();
    expect(text(el, '#compliancePropertyCardAreasError')).toBe('Der er et åbent udbrud');
  });

  it('"Afsluttede (n)" is a fold-out under the table with "Genåbn" only where the server would reopen', async () => {
    closed = [closedArea(5), closedArea(6, {parentId: 5, reopenBlockedBy: 'parent'}),
      closedArea(8, {reopenBlockedBy: 'type'})];
    const el = await render();

    expect(el$(el, '#compliancePropertyAreasClosed').tagName).toBe('DETAILS');
    expect(text(el, '#compliancePropertyCardClosedToggle')).toBe('Afsluttede (3)');
    expect(el.querySelector('#compliancePropertyCardReopen-6')).toBeNull();
    expect(text(el, '#compliancePropertyCardReopenBlocked-6')).toBe('Genåbn området ovenover først');
    expect(text(el, '#compliancePropertyCardReopenBlocked-8')).toBe('Typen er afsluttet');
    expect(text(el, '#compliancePropertyCardClosedTable tbody tr')).toContain('Afsluttet 20.12.2026');

    click(el, '#compliancePropertyCardReopen-5');
    expect(card.reopen).toHaveBeenCalledWith(5);
  });

  describe('with Miljøtilsyn published', () => {
    beforeEach(() => {
      published = true;
      tanks = [tank(4, 'Gyllebeholder 1'), tank(12, 'Gyllebeholder 2', {closedAt: '2026-12-21T10:00:00Z',
        closedReason: 'Revet ned'})];
      closed = [closedArea(12, {name: 'Gyllebeholder 2', kind: PropertyLocationKind.Outdoor})];
    });

    it('a tank row shows its type and alarm and writes them through the tank call', async () => {
      const el = await render();

      expect(miljoetilsyn.setup).toHaveBeenCalledWith([11]);
      expect(el$<HTMLSelectElement>(el, '#compliancePropertyAreasType-4').selectedOptions[0].textContent?.trim())
        .toBe('Gyllebeholder');
      change(el, '#compliancePropertyAreasTankType-4', 'closed');
      expect(miljoetilsyn.updateTank).toHaveBeenLastCalledWith(
        {id: 4, name: 'Gyllebeholder 1', isOpen: false, hasAlarm: false});
      change(el, '#compliancePropertyAreasTankAlarm-4', true);
      expect(miljoetilsyn.updateTank).toHaveBeenLastCalledWith(
        {id: 4, name: 'Gyllebeholder 1', isOpen: true, hasAlarm: true});
      change(el, '#compliancePropertyAreasName-4', 'Beholder øst');
      expect(miljoetilsyn.updateTank).toHaveBeenLastCalledWith(
        {id: 4, name: 'Beholder øst', isOpen: true, hasAlarm: false});
      expect(locations.update).not.toHaveBeenCalled();
    });

    it('a second tank write builds on the first while the tanks are still being read again', async () => {
      const el = await render();
      miljoetilsyn.setup.mockReturnValue(NEVER);

      change(el, '#compliancePropertyAreasTankType-4', 'closed');
      change(el, '#compliancePropertyAreasTankAlarm-4', true);
      expect(miljoetilsyn.updateTank).toHaveBeenLastCalledWith(
        {id: 4, name: 'Gyllebeholder 1', isOpen: false, hasAlarm: true});
    });

    it('a tank whose type is locked by a control cannot change it', async () => {
      tanks = [tank(4, 'Gyllebeholder 1', {hasHadControl: true})];
      const el = await render();

      expect(el$<HTMLSelectElement>(el, '#compliancePropertyAreasTankType-4').disabled).toBe(true);
      expect(el$<HTMLInputElement>(el, '#compliancePropertyAreasTankAlarm-4').disabled).toBe(true);
    });

    it('"+ Tilføj gyllebeholder" creates the next free name as an open tank without alarm', async () => {
      const el = await render();

      click(el, '#compliancePropertyAreasAddTankBtn');
      expect(miljoetilsyn.createTank).toHaveBeenCalledWith(11, {name: 'Gyllebeholder 3', isOpen: true, hasAlarm: false});
    });

    it('"Afslut" on a tank asks "Nedlæg?" and closes it with the reason; Genåbn is Genopret', async () => {
      const el = await render();

      click(el, '#compliancePropertyCardClose-4');
      expect(dialog.open.mock.calls[0][0]).toBe(ComplianceTankCloseDialogComponent);
      expect(dialog.open.mock.calls[0][1].data).toEqual({name: 'Gyllebeholder 1'});
      expect(miljoetilsyn.closeTank).toHaveBeenCalledWith(4, 'Revet ned');
      expect(card.close).not.toHaveBeenCalled();

      expect(text(el, '#compliancePropertyCardClosedTable tbody tr')).toContain('Revet ned');
      click(el, '#compliancePropertyCardReopen-12');
      expect(miljoetilsyn.reopenTank).toHaveBeenCalledWith(12);
      expect(card.reopen).not.toHaveBeenCalled();
    });

    it('a regretted "Nedlæg?" closes nothing', async () => {
      dialog.open.mockReturnValue({afterClosed: () => of(undefined)});
      const el = await render();

      click(el, '#compliancePropertyCardClose-4');
      expect(miljoetilsyn.closeTank).not.toHaveBeenCalled();
    });
  });
});
