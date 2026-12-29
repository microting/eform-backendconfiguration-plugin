import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {LocationModule, PropertyLocationKind, PropertyLocationModel} from '../../models/compliance-locations.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {CompliancePropertyCardService} from '../../services/compliance-property-card.service';
import {CompliancePropertyAreasTabComponent} from './property-areas-tab.component';

const ok = <T>(model?: T) => of({success: true, message: '', model});

const TREE: PropertyLocationModel[] = [1, 2].map(id => ({
  id, parentId: null, kind: PropertyLocationKind.Stable, name: `Stald ${id}`, sortOrder: id, areaTypeId: null,
  modules: [LocationModule.Compliance], allowedModules: [LocationModule.Compliance], liveControlCount: 0, children: [],
}));

/**
 * EM-4: each row's Område select and Betegnelse input are the workspace's flat fields (Skallen), so they sit directly
 * in a `.field`, whose global style (eform-angular-frontend, _workspace-utilities.scss) styles `.field > select` and
 * `.field > input`.
 */
describe('CompliancePropertyAreasTabComponent row fields (EM-4)', () => {
  let fixture: ComponentFixture<CompliancePropertyAreasTabComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [CompliancePropertyAreasTabComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceLocationsService, useValue: {getTree: vi.fn(() => ok(structuredClone(TREE)))}},
        {provide: CompliancePropertyCardService, useValue: {closedAreas: vi.fn(() => ok([]))}},
        {provide: ComplianceMiljoetilsynService, useValue: {
          properties: vi.fn(() => ok({setPublished: false, items: []})),
          setup: vi.fn(() => ok({groups: [], properties: []})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Router, useValue: {navigate: vi.fn()}},
      ],
    });
    TestBed.overrideComponent(CompliancePropertyAreasTabComponent, {
      set: {providers: [{provide: ComplianceAreaTypesService, useValue: {list: vi.fn(() => ok([]))}}]},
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

  it.each([
    ['Område', 'select.location-type'],
    ['Betegnelse', 'input.location-name'],
  ])('puts every row\'s %s control directly in a .field', async (_label, selector) => {
    const el = await render();

    const controls = Array.from(el.querySelectorAll<HTMLElement>(`#compliancePropertyCardAreasTable tbody tr ${selector}`));
    expect(controls).toHaveLength(TREE.length);
    for (const control of controls) {
      expect(control.parentElement!.classList).toContain('field');
    }
  });
});
