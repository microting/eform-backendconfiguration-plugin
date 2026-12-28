import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {LocationModule, PropertyLocationKind} from '../../models/compliance-locations.models';
import {ComplianceAreaTypesMethods} from '../../services/compliance-area-types.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {ComplianceAreasPageComponent} from './areas-page.component';

const C = LocationModule.Compliance;

const TYPES: AreaTypeModel[] = [
  {id: 7, name: 'Farestald', kind: PropertyLocationKind.Stable, color: null, sortOrder: 1, modules: [C],
    closedAt: null, propertyCount: 1},
];

describe('ComplianceAreasPageComponent', () => {
  let fixture: ComponentFixture<ComplianceAreasPageComponent>;
  let api: {get: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};
  let queryParams: Record<string, string>;

  beforeEach(() => {
    queryParams = {};
    // The page provides the real ComplianceAreaTypesService; it reads the types through ApiBaseService.
    api = {get: vi.fn((url: string) => url === ComplianceAreaTypesMethods.AreaTypes
      ? of({success: true, message: '', model: structuredClone(TYPES)})
      : of({success: false, message: `unexpected GET ${url}`}))};
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceAreasPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ApiBaseService, useValue: api},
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
    await fixture.whenStable();
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  it('shows only the customer-wide list of area types: no property picker, no tabs, no places tree (P3)', async () => {
    await render();

    expect(text('#complianceAreasTitle')).toBe('Områder');
    expect(q('app-compliance-area-types-panel')).not.toBeNull();
    expect(q('#complianceAreasProperty')).toBeNull();
    expect(q('#complianceAreasTabs')).toBeNull();
    expect(q('#complianceAreasTabPlaces')).toBeNull();
    expect(q('app-compliance-locations-tree')).toBeNull();
    expect(api.get).toHaveBeenCalledWith(ComplianceAreaTypesMethods.AreaTypes);
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('sends an old "Steder på ejendommen" link on to the property card with its places tree open', async () => {
    queryParams = {propertyId: '12', tab: 'places'};
    await render();

    expect(router.navigate).toHaveBeenCalledTimes(1);
    expect(router.navigate).toHaveBeenCalledWith([COMPLIANCE_MODULE_URL, 'properties', 12],
      {queryParams: {tab: 'areas', places: 'edit'}, replaceUrl: true});
  });

  it('stays on the list for ?tab=places without a valid property, and for any other tab', async () => {
    for (const params of [{tab: 'places'}, {tab: 'places', propertyId: 'x'}, {tab: 'places', propertyId: '0'},
      {tab: 'types', propertyId: '12'}]) {
      fixture?.destroy();
      queryParams = params;
      await render();
      expect(q('app-compliance-area-types-panel'), JSON.stringify(params)).not.toBeNull();
    }
    expect(router.navigate).not.toHaveBeenCalled();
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
