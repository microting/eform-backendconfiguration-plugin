import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {EMPTY, of, throwError} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {LocationModule, PropertyLocationKind, PropertyLocationModel} from '../../models/compliance-locations.models';
import {PropertyCardClosedAreaModel, propertyAddressLine} from '../../models/compliance-property-card.models';
import {ComplianceAreaTypesMethods} from '../../services/compliance-area-types.service';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {CompliancePropertyCardService} from '../../services/compliance-property-card.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {flattenLocations} from '../locations-tree/locations-tree.component';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {CompliancePropertyDialogComponent} from '../properties-page/property-dialog/property-dialog.component';
import {
  CompliancePropertyCardPageComponent,
  bulkModules,
  closedRows,
  propertyCardTab,
} from './property-card-page.component';

const C = LocationModule.Compliance;
const T = LocationModule.TailBite;

function area(id: number, name: string, extra: Partial<PropertyLocationModel> = {}): PropertyLocationModel {
  return {id, parentId: null, kind: PropertyLocationKind.Stable, name, sortOrder: 1, areaTypeId: null, modules: [C],
    allowedModules: [C], liveControlCount: 0, children: [], ...extra};
}

const TREE: PropertyLocationModel[] = [
  area(1, 'Farestald 1', {areaTypeId: 7, modules: [C, T], allowedModules: [C, T], children: [
    area(2, 'Sektion A', {parentId: 1, kind: PropertyLocationKind.Room, liveControlCount: 3}),
  ]}),
  area(3, 'Kontor', {kind: PropertyLocationKind.Room}),
];

const TYPES: AreaTypeModel[] = [
  {id: 7, name: 'Farestald', kind: PropertyLocationKind.Stable, color: '#d04d4d', sortOrder: 1, modules: [C],
    closedAt: null, propertyCount: 1},
];

function closedArea(id: number, extra: Partial<PropertyCardClosedAreaModel> = {}): PropertyCardClosedAreaModel {
  return {id, parentId: null, name: `Lukket ${id}`, kind: PropertyLocationKind.Stable, areaTypeId: null,
    closedAt: '2026-12-20T10:00:00Z', reopenBlockedBy: null, ...extra};
}

describe('property card helpers', () => {
  it('propertyCardTab reads the four tabs and opens "Stalde og områder" otherwise', () => {
    expect(['areas', 'workers', 'controls', 'master-data', 'eboard', null].map(propertyCardTab))
      .toEqual(['areas', 'workers', 'controls', 'master-data', 'areas', 'areas']);
  });

  it('bulkModules offers the modules any ticked area may use, in enum order', () => {
    const rows = flattenLocations(structuredClone(TREE));
    expect(bulkModules(rows, new Set([3]))).toEqual([C]);
    expect(bulkModules(rows, new Set([3, 1]))).toEqual([C, T]);
    expect(bulkModules(rows, new Set())).toEqual([]);
  });

  it('closedRows indents an area under the closed area above it only', () => {
    const rows = closedRows([closedArea(1), closedArea(2, {parentId: 1}), closedArea(3, {parentId: 2}),
      closedArea(4, {parentId: 99})]);
    expect(rows.map(r => r.depth)).toEqual([0, 1, 2, 0]);
  });

  it('propertyAddressLine prefers the structured address and falls back to the free one', () => {
    expect(propertyAddressLine({address: 'Gl. adresse', street: 'Kortvej 6', zipCode: '7100', city: 'Vejle'}))
      .toBe('Kortvej 6, 7100 Vejle');
    expect(propertyAddressLine({address: 'Gl. adresse', street: null, zipCode: null, city: null})).toBe('Gl. adresse');
    expect(propertyAddressLine({address: null, street: null, zipCode: null, city: null})).toBe('');
  });
});

describe('CompliancePropertyCardPageComponent', () => {
  let fixture: ComponentFixture<CompliancePropertyCardPageComponent>;
  let card: Record<string, ReturnType<typeof vi.fn>>;
  let locations: Record<string, ReturnType<typeof vi.fn>>;
  let workers: {list: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};
  let dialog: {open: ReturnType<typeof vi.fn>};
  let queryParams: Record<string, string>;
  let closed: PropertyCardClosedAreaModel[];

  beforeEach(() => {
    queryParams = {};
    closed = [];
    card = {
      get: vi.fn(() => of({success: true, message: '', model: {id: 11, name: 'Kortgården', address: 'Gl. adresse',
        street: 'Kortvej 6', zipCode: '7100', city: 'Vejle', chr: '123456', cvr: null, ownerName: 'Ejer ApS'}})),
      closedAreas: vi.fn(() => of({success: true, message: '', model: structuredClone(closed)})),
      controls: vi.fn(() => of({success: true, message: '', model: {liveControlCount: 5, rollouts: [
        {rolloutId: 4, name: 'Kontrolplan', controlSetName: 'Sæt A', liveControlCount: 5},
      ]}})),
      close: vi.fn(() => of({success: true, message: ''})),
      reopen: vi.fn(() => of({success: true, message: ''})),
    };
    locations = {
      getTree: vi.fn(() => of({success: true, message: '', model: structuredClone(TREE)})),
      setModuleOnMany: vi.fn(() => of({success: true, message: '', model: {changed: [3], unchanged: [], refused: [
        {locationId: 1, reason: 'SharedLocationModuleInUse', message: 'Bruges af Halebid'},
      ]}})),
    };
    workers = {list: vi.fn(() => of({success: true, message: '', model: {activeCount: 1, resignedCount: 0, rows: [
      {siteId: 9, firstName: 'Mette', lastName: 'Kort', initials: 'MK', roleName: 'Driftsleder', phone: '12345678',
        tags: [{id: 1, name: 'Miljøteam'}]},
    ]}}))};
    router = {navigate: vi.fn()};
    dialog = {open: vi.fn(() => ({afterClosed: () => of({savedId: 11})}))};
    TestBed.configureTestingModule({
      imports: [CompliancePropertyCardPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: CompliancePropertyCardService, useValue: card},
        {provide: ComplianceLocationsService, useValue: locations},
        {provide: ComplianceWorkersService, useValue: workers},
        // The page provides the real ComplianceAreaTypesService; it reads the types through ApiBaseService.
        {provide: ApiBaseService, useValue: {get: vi.fn((url: string) => url === ComplianceAreaTypesMethods.AreaTypes
          ? of({success: true, message: '', model: structuredClone(TYPES)})
          : of({success: false, message: `unexpected GET ${url}`}))}},
        {provide: Router, useValue: router},
        {provide: MatDialog, useValue: dialog},
        {provide: ActivatedRoute, useValue: {get snapshot() {
          return {paramMap: convertToParamMap({id: '11'}), queryParamMap: convertToParamMap(queryParams)};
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

  async function render(): Promise<HTMLElement> {
    fixture = TestBed.createComponent(CompliancePropertyCardPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
    return fixture.nativeElement as HTMLElement;
  }

  function click(el: HTMLElement, selector: string): void {
    const target = el.querySelector<HTMLElement>(selector);
    expect(target, selector).not.toBeNull();
    target!.click();
    detectChanges(fixture);
  }

  function text(el: HTMLElement, selector: string): string {
    return el.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  }

  it('reads the property from the route and shows the header, the four tabs and the empty N5 slot', async () => {
    const el = await render();

    expect(card.get).toHaveBeenCalledWith(11);
    expect(workers.list).toHaveBeenCalledWith({tab: 'active', propertyId: 11});
    expect(text(el, '#compliancePropertyCardName')).toBe('Kortgården');
    expect(text(el, '#compliancePropertyCardIdentity')).toBe('CHR 123456 · Ejer ApS');
    expect(Array.from(el.querySelectorAll('#compliancePropertyCardTabs .compliance-property-card-tab__label'))
      .map(t => t.textContent?.trim()))
      .toEqual(['Stalde og områder', 'Medarbejdere', 'Kontroller', 'Stamdata']);
    expect(el.querySelector('#compliancePropertyCardReadiness')?.children.length).toBe(0);
    expect(el.querySelector('#complianceModuleTabs')).toBeNull();
  });

  it('opens the tab ?tab= names and writes a change back', async () => {
    queryParams = {tab: 'master-data'};
    const el = await render();

    expect(text(el, '#compliancePropertyCardMasterAddress')).toBe('Kortvej 6, 7100 Vejle');
    expect(text(el, '#compliancePropertyCardMasterCvr')).toBe('–');

    click(el, '#compliancePropertyCardTabControls');
    expect(router.navigate).toHaveBeenCalledWith([], {queryParams: {tab: 'controls'}, replaceUrl: true});
    expect(text(el, '#compliancePropertyCardControlsSummary')).toBe(
      '5 aktive kontroller. Kontroller sættes op i Egenkontrol.');
  });

  it('shows the open areas as a tree with type, kind and "Bruges i"', async () => {
    const el = await render();

    const rows = Array.from(el.querySelectorAll<HTMLElement>('#compliancePropertyCardAreasTable tbody tr'));
    expect(rows.map(r => [r.dataset['locationId'], r.dataset['depth']])).toEqual([['1', '0'], ['2', '1'], ['3', '0']]);
    expect(rows[0].querySelector('.location-type')?.textContent?.trim()).toBe('Farestald');
    expect(rows[0].querySelector('.location-modules')?.textContent?.replace(/\s+/g, ' ').trim())
      .toBe(`${da['Tail biting: module Compliance']}, ${da['Tail biting: module Tail biting']}`);
  });

  it('"+ ‹modul›" on the ticked areas calls the bulk endpoint and names the refused ones', async () => {
    const el = await render();

    click(el, '#compliancePropertyCardSelect-1');
    click(el, '#compliancePropertyCardSelect-3');
    click(el, `#compliancePropertyCardAddModule-${T}`);

    expect(locations.setModuleOnMany).toHaveBeenCalledWith(11, {locationIds: [1, 3], module: T, enabled: true});
    expect(text(el, '#compliancePropertyCardRefused')).toContain('Farestald 1: Bruges af Halebid');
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
    // The host's interceptor completes the 409 without a value.
    card.close.mockReturnValueOnce(EMPTY);
    const el = await render();
    const withControls = structuredClone(TREE);
    withControls[1].liveControlCount = 2;
    locations.getTree.mockReturnValue(of({success: true, message: '', model: withControls}));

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
    expect(el.querySelector('#compliancePropertyCardAreasError')).not.toBeNull();
  });

  it('"Afsluttede (n)" offers "Genåbn" only where the server would reopen', async () => {
    closed = [closedArea(5), closedArea(6, {parentId: 5, reopenBlockedBy: 'parent'}),
      closedArea(8, {reopenBlockedBy: 'type'})];
    const el = await render();

    expect(text(el, '#compliancePropertyCardClosedToggle')).toBe('Afsluttede (3)');
    click(el, '#compliancePropertyCardClosedToggle');
    expect(el.querySelector('#compliancePropertyCardReopen-6')).toBeNull();
    expect(text(el, '#compliancePropertyCardReopenBlocked-6')).toBe('Genåbn området ovenover først');
    expect(text(el, '#compliancePropertyCardReopenBlocked-8')).toBe('Typen er afsluttet');
    expect(text(el, '#compliancePropertyCardClosedTable tbody tr')).toContain('Afsluttet 20.12.2026');

    click(el, '#compliancePropertyCardReopen-5');
    expect(card.reopen).toHaveBeenCalledWith(5);
  });

  it('says so when there are no areas, and links on to the other pages through the router', async () => {
    locations.getTree.mockReturnValue(of({success: true, message: '', model: []}));
    const el = await render();

    expect(text(el, '#compliancePropertyCardNoAreas')).toBe(
      'Ingen områder endnu. Sæt dem op i Ejendomme › Opsætning.');
    click(el, '#compliancePropertyCardBreadcrumbProperties');
    expect(router.navigate).toHaveBeenCalledWith([`${COMPLIANCE_MODULE_URL}/properties/overview`]);
  });

  it('"Redigér stamdata" opens the R7 dialog on the property and reads the card again after a save', async () => {
    const el = await render();

    click(el, '#compliancePropertyCardEditBtn');

    expect(dialog.open).toHaveBeenCalledTimes(1);
    const [component, config] = dialog.open.mock.calls[0];
    expect(component).toBe(CompliancePropertyDialogComponent);
    expect(config.data.row).toMatchObject({id: 11, name: 'Kortgården', street: 'Kortvej 6', zipCode: '7100',
      city: 'Vejle', chr: '123456', cvr: null, ownerName: 'Ejer ApS'});
    expect(card.get).toHaveBeenCalledTimes(2);
  });

  it('a cancelled "Redigér stamdata" reads nothing again', async () => {
    dialog.open.mockReturnValue({afterClosed: () => of(undefined)});
    const el = await render();

    click(el, '#compliancePropertyCardEditBtn');
    expect(card.get).toHaveBeenCalledTimes(1);
  });

  it('lists the workers with access, read-only', async () => {
    queryParams = {tab: 'workers'};
    const el = await render();

    const cells = Array.from(el.querySelectorAll('#compliancePropertyCardWorkersTable tbody tr td'))
      .map(td => td.textContent?.trim());
    expect(cells).toEqual(['Mette Kort', 'MK', 'Driftsleder', 'Miljøteam']);
  });

  it('Medarbejdere has Skallen\'s four columns, the groups as chips and "—" in empty cells', async () => {
    workers.list.mockReturnValue(of({success: true, message: '', model: {activeCount: 2, resignedCount: 0, rows: [
      {siteId: 9, firstName: 'Mette', lastName: 'Kort', initials: 'MK', roleName: 'Driftsleder', phone: '',
        tags: [{id: 1, name: 'Miljøteam'}, {id: 2, name: 'Team 1'}]},
      {siteId: 10, firstName: 'tester', lastName: 'login', initials: null, roleName: null, phone: '', tags: []},
    ]}}));
    queryParams = {tab: 'workers'};
    const el = await render();

    expect(Array.from(el.querySelectorAll('#compliancePropertyCardWorkersTable thead th')).map(th => th.textContent?.trim()))
      .toEqual(['Medarbejder', 'Initialer', 'Rolle', 'Grupper']);
    const rows = el.querySelectorAll('#compliancePropertyCardWorkersTable tbody tr');
    expect(Array.from(rows[0].querySelectorAll('.chip')).map(c => c.textContent?.trim())).toEqual(['Miljøteam', 'Team 1']);
    expect(Array.from(rows[1].querySelectorAll('td')).map(td => td.textContent?.trim()))
      .toEqual(['tester login', '—', '—', '—']);
    click(el, '#compliancePropertyCardOpenWorkers');
    expect(router.navigate).toHaveBeenCalledWith([`${COMPLIANCE_MODULE_URL}/workers`]);
  });

  it('the header has "Redigér stamdata" in the title row and the numbers in bold', async () => {
    const el = await render();

    const titleRow = el.querySelector('#compliancePropertyCardTitle')!.parentElement!;
    expect(titleRow.querySelector('#compliancePropertyCardEditBtn')).not.toBeNull();
    expect(Array.from(el.querySelectorAll('#compliancePropertyCardIdentity b')).map(b => b.textContent)).toEqual(['123456']);
  });

  it('the tabs are underline tabs with an icon each and the counts once read', async () => {
    const el = await render();

    const tabs = Array.from(el.querySelectorAll<HTMLElement>('#compliancePropertyCardTabs [mat-tab-link]'));
    expect(tabs.map(t => t.querySelector('mat-icon')?.textContent?.trim()))
      .toEqual(['location_on', 'group', 'fact_check', 'info']);
    expect(tabs.map(t => t.querySelector('.compliance-property-card-tab__count')?.textContent?.trim() ?? null))
      .toEqual(['3', '1', '5', null]);
    expect(tabs[0].getAttribute('aria-selected')).toBe('true');
    expect(el.querySelector('#compliancePropertyCardTabPanel')?.getAttribute('role')).toBe('tabpanel');
  });

  it('Kontroller is one card named after the property, with "Åbn Egenkontrol › Program" and "Åbn Status"', async () => {
    card.controls.mockReturnValue(of({success: true, message: '', model: {liveControlCount: 1, rollouts: []}}));
    queryParams = {tab: 'controls'};
    const el = await render();

    expect(text(el, '#compliancePropertyCardControlsTitle')).toBe('Compliance på Kortgården');
    expect(text(el, '#compliancePropertyCardControlsSummary')).toBe('1 aktiv kontrol. Kontroller sættes op i Egenkontrol.');
    expect(text(el, '#compliancePropertyCardOpenProgram')).toBe('Åbn Egenkontrol › Program');
    click(el, '#compliancePropertyCardOpenProgram');
    expect(router.navigate).toHaveBeenCalledWith([`${COMPLIANCE_MODULE_URL}/program`]);
    click(el, '#compliancePropertyCardOpenStatus');
    expect(router.navigate).toHaveBeenCalledWith([`${COMPLIANCE_MODULE_URL}/status`]);
  });

  it('Stamdata is a two-column grid of Adresse, CHR, CVR and Ejer with its own "Redigér stamdata"', async () => {
    queryParams = {tab: 'master-data'};
    const el = await render();

    expect(Array.from(el.querySelectorAll('#compliancePropertyCardMasterData dt')).map(dt => dt.textContent?.trim()))
      .toEqual(['Adresse', 'CHR-nr.', 'CVR-nr.', 'Ejer (organisation)']);
    expect(text(el, '#compliancePropertyCardMasterOwner')).toBe('Ejer ApS');
    click(el, '#compliancePropertyCardMasterEditBtn');
    expect(dialog.open).toHaveBeenCalledTimes(1);
    expect(dialog.open.mock.calls[0][0]).toBe(CompliancePropertyDialogComponent);
  });

  it('a property that cannot be read shows an error instead of the tabs', async () => {
    card.get.mockReturnValue(of({success: false, message: 'ComplianceLocationPropertyNotFound'}));
    const el = await render();

    expect(el.querySelector('#compliancePropertyCardError')).not.toBeNull();
    expect(el.querySelector('#compliancePropertyCardTabs')).toBeNull();
  });
});
