import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {By} from '@angular/platform-browser';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {LocationModule, PropertyLocationKind, PropertyLocationModel} from '../../models/compliance-locations.models';
import {CompliancePropertyCardService} from '../../services/compliance-property-card.service';
import {CompliancePropertyReadinessService} from '../../services/compliance-property-readiness.service';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceLocationsTreeComponent} from '../locations-tree/locations-tree.component';
import {CompliancePropertyCardPageComponent, PROPERTY_CARD_EDIT_PLACES_PARAMS} from './property-card-page.component';

const C = LocationModule.Compliance;

const TREE: PropertyLocationModel[] = [
  {id: 1, parentId: null, kind: PropertyLocationKind.Stable, name: 'Stald 1', sortOrder: 1, areaTypeId: null,
    modules: [C], allowedModules: [C], liveControlCount: 0, children: []},
];

/**
 * P3 (GAP-omraader A): Ejendomme › Områder lists only the customer's types, so a property's places are edited on its
 * card: "Redigér steder" on "Stalde og områder" swaps the areas for the places tree, and `?places=edit` opens it.
 */
describe('CompliancePropertyCardPageComponent: Redigér steder', () => {
  let fixture: ComponentFixture<CompliancePropertyCardPageComponent>;
  let router: {navigate: ReturnType<typeof vi.fn>};
  let locations: {getTree: ReturnType<typeof vi.fn>};
  let readiness: {get: ReturnType<typeof vi.fn>};
  let queryParams: Record<string, string>;

  beforeEach(() => {
    queryParams = {};
    router = {navigate: vi.fn(() => Promise.resolve(true))};
    locations = {getTree: vi.fn(() => of({success: true, message: '', model: structuredClone(TREE)}))};
    readiness = {get: vi.fn(() => of({success: false, message: ''}))};
    TestBed.configureTestingModule({
      imports: [CompliancePropertyCardPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: CompliancePropertyReadinessService, useValue: readiness},
        {provide: CompliancePropertyCardService, useValue: {
          get: vi.fn(() => of({success: true, message: '', model: {id: 11, name: 'Stedgården', address: 'Stedvej 1',
            street: null, zipCode: null, city: 'Vejle', chr: null, cvr: null, ownerName: null}})),
          closedAreas: vi.fn(() => of({success: true, message: '', model: []})),
          controls: vi.fn(() => of({success: true, message: '', model: {liveControlCount: 0, rollouts: []}})),
        }},
        {provide: ComplianceLocationsService, useValue: locations},
        {provide: ComplianceWorkersService, useValue: {list: vi.fn(() => of({success: true, message: '',
          model: {activeCount: 0, resignedCount: 0, rows: []}}))}},
        {provide: ApiBaseService, useValue: {get: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: Router, useValue: router},
        {provide: MatDialog, useValue: {open: vi.fn()}},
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
    el.querySelector<HTMLButtonElement>(selector)!.click();
    detectChanges(fixture);
  }

  const toggle = (el: HTMLElement) => el.querySelector<HTMLButtonElement>('#compliancePropertyCardEditPlacesToggle');
  const treeOf = () => fixture.debugElement.query(By.directive(ComplianceLocationsTreeComponent))
    .componentInstance as ComplianceLocationsTreeComponent;

  it('"Redigér steder" swaps the areas for the places tree of this property, and back', async () => {
    const el = await render();

    expect(toggle(el)?.textContent?.trim()).toBe('Redigér steder');
    expect(el.querySelector('#compliancePropertyCardAreasTable')).not.toBeNull();
    expect(el.querySelector('app-compliance-locations-tree')).toBeNull();

    click(el, '#compliancePropertyCardEditPlacesToggle');
    await fixture.whenStable();
    detectChanges(fixture);
    expect(router.navigate).toHaveBeenLastCalledWith([], {queryParams: PROPERTY_CARD_EDIT_PLACES_PARAMS, replaceUrl: true});
    expect(toggle(el)?.getAttribute('aria-pressed')).toBe('true');
    expect(toggle(el)?.textContent?.trim()).toBe('Tilbage til områderne');
    expect(el.querySelector('#compliancePropertyCardAreasTable')).toBeNull();
    expect(el.querySelector('#compliancePropertyCardClosedToggle')).toBeNull();
    expect(treeOf().propertyId).toBe(11);
    // The tree's own "+ Nyt sted" and "Hent gyllebeholdere": the editing Områder › Steder had.
    expect(el.querySelector('#complianceLocationNewBtn')).not.toBeNull();
    expect(el.querySelector('#complianceLocationTanksBtn')).not.toBeNull();
    expect(el.querySelector('#complianceLocationsTable')).not.toBeNull();

    click(el, '#compliancePropertyCardEditPlacesToggle');
    expect(router.navigate).toHaveBeenLastCalledWith([], {queryParams: {tab: 'areas'}, replaceUrl: true});
    expect(el.querySelector('app-compliance-locations-tree')).toBeNull();
    expect(el.querySelector('#compliancePropertyCardAreasTable')).not.toBeNull();
  });

  it('opens the places tree from ?tab=areas&places=edit, and not on another tab', async () => {
    queryParams = {...PROPERTY_CARD_EDIT_PLACES_PARAMS};
    let el = await render();
    expect(el.querySelector('app-compliance-locations-tree')).not.toBeNull();
    expect(router.navigate).not.toHaveBeenCalled();

    fixture.destroy();
    queryParams = {tab: 'workers', places: 'edit'};
    el = await render();
    click(el, '#compliancePropertyCardTabAreas');
    expect(el.querySelector('app-compliance-locations-tree')).toBeNull();
  });

  it('leaving the tab leaves the places tree', async () => {
    queryParams = {...PROPERTY_CARD_EDIT_PLACES_PARAMS};
    const el = await render();
    click(el, '#compliancePropertyCardTabWorkers');
    click(el, '#compliancePropertyCardTabAreas');
    expect(el.querySelector('app-compliance-locations-tree')).toBeNull();
    expect(el.querySelector('#compliancePropertyCardAreasTable')).not.toBeNull();
  });

  it('reads the areas and "Klar til drift" again after a write in the tree', async () => {
    queryParams = {...PROPERTY_CARD_EDIT_PLACES_PARAMS};
    await render();
    const treeReads = locations.getTree.mock.calls.length;
    const readinessReads = readiness.get.mock.calls.length;

    treeOf().changed.emit();

    expect(locations.getTree.mock.calls.length).toBeGreaterThan(treeReads);
    expect(readiness.get).toHaveBeenCalledTimes(readinessReads + 1);
  });
});
