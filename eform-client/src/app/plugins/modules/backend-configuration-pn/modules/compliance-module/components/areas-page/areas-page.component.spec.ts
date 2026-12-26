import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService} from '../../../../services';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {LocationModule, PropertyLocationKind, PropertyLocationModel} from '../../models/compliance-locations.models';
import {ComplianceAreaTypesMethods} from '../../services/compliance-area-types.service';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {ComplianceAreasPageComponent} from './areas-page.component';

const C = LocationModule.Compliance;

const TREE: PropertyLocationModel[] = [
  {id: 1, parentId: null, kind: PropertyLocationKind.Stable, name: 'Stald 1', sortOrder: 1, areaTypeId: 7,
    modules: [C], allowedModules: [C], liveControlCount: 0, children: []},
];

const TYPES: AreaTypeModel[] = [
  {id: 7, name: 'Farestald', kind: PropertyLocationKind.Stable, color: null, sortOrder: 1, modules: [C],
    closedAt: null, propertyCount: 1},
];

describe('ComplianceAreasPageComponent', () => {
  let fixture: ComponentFixture<ComplianceAreasPageComponent>;
  let locations: Record<string, ReturnType<typeof vi.fn>>;
  let api: {get: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};
  let queryParams: Record<string, string>;
  let properties: {getAllPropertiesDictionary: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    queryParams = {};
    locations = {getTree: vi.fn(() => of({success: true, message: '', model: structuredClone(TREE)}))};
    // The page provides the real ComplianceAreaTypesService; it reads the types through ApiBaseService.
    api = {get: vi.fn((url: string) => url === ComplianceAreaTypesMethods.AreaTypes
      ? of({success: true, message: '', model: structuredClone(TYPES)})
      : of({success: false, message: `unexpected GET ${url}`}))};
    router = {navigate: vi.fn()};
    properties = {getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: [
      {id: 11, name: 'Ejendom A'}, {id: 12, name: 'Ejendom B'},
    ]}))};
    TestBed.configureTestingModule({
      imports: [ComplianceAreasPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceLocationsService, useValue: locations},
        {provide: ApiBaseService, useValue: api},
        {provide: BackendConfigurationPnPropertiesService, useValue: properties},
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
    fixture = TestBed.createComponent(ComplianceAreasPageComponent);
    detectChanges(fixture);
    await settle();
  }

  /** ngModel writes to the DOM a microtask after the change detection that set the model. */
  async function settle(): Promise<void> {
    await fixture.whenStable();
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  async function click(selector: string): Promise<void> {
    q<HTMLButtonElement>(selector)!.click();
    detectChanges(fixture);
    await settle();
  }

  const typeReads = () => api.get.mock.calls.filter(([url]) => url === ComplianceAreaTypesMethods.AreaTypes).length;

  it('shows "Typer (hele kunden)" and "Steder på ejendommen", with Typer first and active by default', async () => {
    await render();

    expect(text('#complianceAreasTitle')).toBe('Områder');
    const tabs = Array.from(fixture.nativeElement.querySelectorAll('#complianceAreasTabs [role="tab"]')) as HTMLElement[];
    expect(tabs.map(t => [t.id, t.textContent!.trim()])).toEqual([
      ['complianceAreasTabTypes', 'Typer (hele kunden)'],
      ['complianceAreasTabPlaces', 'Steder på ejendommen'],
    ]);
    expect(tabs.map(t => t.classList.contains('tab--active'))).toEqual([true, false]);
    expect(tabs.map(t => t.getAttribute('aria-selected'))).toEqual(['true', 'false']);
    expect(q('app-compliance-area-types-panel')).not.toBeNull();
    expect(q('app-compliance-locations-tree')).toBeNull();
    expect(locations.getTree).not.toHaveBeenCalled();
    // No property given: the first one.
    expect(q<HTMLSelectElement>('#complianceAreasProperty')!.selectedOptions[0].textContent!.trim()).toBe('Ejendom A');
    expect(text('label[for="complianceAreasProperty"]')).toBe('Ejendom');
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('opens the tab and property from the query parameters and writes a change back', async () => {
    queryParams = {propertyId: '12', tab: 'places'};
    await render();

    expect(q('#complianceAreasTabPlaces')!.classList.contains('tab--active')).toBe(true);
    expect(q<HTMLSelectElement>('#complianceAreasProperty')!.selectedOptions[0].textContent!.trim()).toBe('Ejendom B');
    expect(locations.getTree).toHaveBeenCalledWith(12);
    expect(router.navigate).not.toHaveBeenCalled();

    const select = q<HTMLSelectElement>('#complianceAreasProperty')!;
    select.value = select.options[0].value;
    select.dispatchEvent(new Event('change'));
    detectChanges(fixture);
    await settle();
    expect(locations.getTree).toHaveBeenLastCalledWith(11);
    expect(router.navigate).toHaveBeenLastCalledWith([], {queryParams: {propertyId: 11, tab: 'places'}, replaceUrl: true});

    await click('#complianceAreasTabTypes');
    expect(router.navigate).toHaveBeenLastCalledWith([], {queryParams: {propertyId: 11, tab: 'types'}, replaceUrl: true});
    expect(q('app-compliance-locations-tree')).toBeNull();
    expect(q('app-compliance-area-types-panel')).not.toBeNull();
  });

  it('falls back to the first property when the given one is not among them', async () => {
    queryParams = {propertyId: '99', tab: 'places'};
    await render();
    expect(locations.getTree).toHaveBeenCalledTimes(1);
    expect(locations.getTree).toHaveBeenCalledWith(11);
  });

  it('shows the tree for the chosen property with the Type column on the Steder tab', async () => {
    await render();
    await click('#complianceAreasTabPlaces');

    expect(router.navigate).toHaveBeenLastCalledWith([], {queryParams: {propertyId: 11, tab: 'places'}, replaceUrl: true});
    expect(locations.getTree).toHaveBeenCalledWith(11);
    expect(q('app-compliance-area-types-panel')).toBeNull();
    expect(text('#complianceLocationTypeHeader')).toBe('Type');
    expect(q<HTMLSelectElement>('#complianceLocationType-1')!.selectedOptions[0].textContent!.trim()).toBe('Farestald');

    // Switching tabs re-creates the tree, so it reads the types again: one read by the panel on Typer, one by the
    // new tree on Steder.
    const reads = typeReads();
    await click('#complianceAreasTabTypes');
    expect(typeReads(), 'the panel reads the types').toBe(reads + 1);
    await click('#complianceAreasTabPlaces');
    expect(typeReads(), 'the re-created tree reads the types').toBe(reads + 2);
    expect(locations.getTree).toHaveBeenCalledTimes(2);
  });

  it('leads back to Planlægning on the property it shows', async () => {
    queryParams = {propertyId: '12', tab: 'places'};
    await render();
    const planningTab = q<HTMLAnchorElement>('#complianceModuleTab-planning')!;
    expect(planningTab.getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/planning?propertyId=12`);
    planningTab.click();
    expect(router.navigate).toHaveBeenLastCalledWith([`${COMPLIANCE_MODULE_URL}/planning`], {queryParams: {propertyId: 12}});
  });

  it('says so when the properties cannot be read, and the types still show', async () => {
    properties.getAllPropertiesDictionary.mockReturnValue(throwError(() => new Error('down')));
    queryParams = {tab: 'places'};
    await render();
    expect(text('div.alert#complianceAreasPropertiesError')).toBe('Kunne ikke hente ejendomme');
    expect(q('#complianceAreasNoProperties')).toBeNull();
    expect(locations.getTree).not.toHaveBeenCalled();
    await click('#complianceAreasTabTypes');
    expect(q('app-compliance-area-types-panel')).not.toBeNull();

    properties.getAllPropertiesDictionary.mockReturnValue(of({success: false, message: ''}));
    fixture.destroy();
    queryParams = {tab: 'places'};
    await render();
    expect(text('#complianceAreasPropertiesError')).toBe('Kunne ikke hente ejendomme');
  });

  it('says "Der er ingen ejendomme endnu" on Steder when the customer has no property', async () => {
    properties.getAllPropertiesDictionary.mockReturnValue(of({success: true, message: '', model: []}));
    queryParams = {tab: 'places'};
    await render();
    expect(text('#complianceAreasNoProperties')).toBe('Der er ingen ejendomme endnu. Opret en ejendom først.');
    expect(q('#complianceAreasPropertiesError')).toBeNull();
    expect(q('app-compliance-locations-tree')).toBeNull();
  });

  it('marks Områder active in the module tabs', async () => {
    await render();
    const links = Array.from(fixture.nativeElement.querySelectorAll('#complianceModuleTabs a.tab')) as HTMLAnchorElement[];
    expect(links.map(a => a.textContent!.trim()))
      .toEqual(['Skabeloner', 'Program', 'Planlægning', 'Områder', 'Kalender', 'Status', 'Rapporter', 'Medarbejdere', 'Ejendomme']);
    expect(q('#complianceModuleTab-areas')!.classList.contains('tab--active')).toBe(true);
    expect(q('#complianceModuleTab-areas')!.getAttribute('aria-current')).toBe('page');
  });
});
