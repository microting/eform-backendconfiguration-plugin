import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  LocationModule,
  PropertyLocationKind,
  PropertyLocationModel,
} from '../../models/compliance-locations.models';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceLocationsTreeComponent, mayShowModule, moduleBoxes} from './locations-tree.component';

const C = LocationModule.Compliance;
const A = LocationModule.Adhoc;
const F = LocationModule.TankTasks;
const ALL = [C, LocationModule.TailBite, LocationModule.Chemicals, A, F];

function area(id: number, parentId: number | null, kind: PropertyLocationKind, modules: LocationModule[],
              children: PropertyLocationModel[] = []): PropertyLocationModel {
  return {id, parentId, kind, name: `Område ${id}`, sortOrder: id, modules, allowedModules: ALL, liveControlCount: 0,
    children};
}

/** While the switch is on the server allows Flydelag on any area; the tree offers it on a slurry tank's area only. */
describe('ComplianceLocationsTreeComponent Flydelag box', () => {
  it('shows Flydelag on a top-level outdoor area', () => {
    const outdoor = area(1, null, PropertyLocationKind.Outdoor, [C]);
    expect(mayShowModule(outdoor, F)).toBe(true);
    expect(moduleBoxes(outdoor).map(b => b.module)).toContain(F);
  });

  it('hides Flydelag on a top-level stable or room, and on an outdoor area below another', () => {
    for (const location of [
      area(1, null, PropertyLocationKind.Stable, [C]),
      area(2, null, PropertyLocationKind.Room, [C]),
      area(3, 1, PropertyLocationKind.Outdoor, [C]),
    ]) {
      expect(mayShowModule(location, F)).toBe(false);
      expect(moduleBoxes(location).map(b => b.module)).toEqual([C, LocationModule.TailBite, LocationModule.Chemicals, A]);
    }
  });

  it('keeps Flydelag, ticked, where the area already uses it', () => {
    const room = area(2, 1, PropertyLocationKind.Room, [C, F]);
    const box = moduleBoxes(room).find(b => b.module === F);
    expect(box).toEqual(expect.objectContaining({checked: true, disabled: false}));
  });

  it('leaves every other module alone', () => {
    const room = area(2, 1, PropertyLocationKind.Room, [C]);
    for (const module of [C, LocationModule.TailBite, LocationModule.Chemicals, A]) {
      expect(mayShowModule(room, module)).toBe(true);
    }
  });

  describe('in the tree', () => {
    let fixture: ComponentFixture<ComplianceLocationsTreeComponent>;

    beforeEach(() => {
      const tree = [
        area(1, null, PropertyLocationKind.Outdoor, [C], [area(4, 1, PropertyLocationKind.Outdoor, [C])]),
        area(2, null, PropertyLocationKind.Stable, [C]),
      ];
      TestBed.configureTestingModule({
        imports: [ComplianceLocationsTreeComponent, TranslateModule.forRoot()],
        providers: [{provide: ComplianceLocationsService, useValue: {
          getTree: vi.fn(() => of({success: true, message: '', model: structuredClone(tree)})),
          setModules: vi.fn(() => of({success: true, message: ''})),
        }}],
      });
      const translate = TestBed.inject(TranslateService);
      translate.setTranslation('da', da);
      translate.use('da');
    });

    afterEach(() => fixture?.destroy());

    it('offers the Flydelag box on the top-level outdoor area only', async () => {
      fixture = TestBed.createComponent(ComplianceLocationsTreeComponent);
      fixture.componentRef.setInput('propertyId', 11);
      detectChanges(fixture);
      await fixture.whenStable();
      detectChanges(fixture);

      const box = (id: number, module: LocationModule) =>
        fixture.nativeElement.querySelector(`#complianceLocationModule-${id}-${module}`);
      expect(box(1, F)).not.toBeNull();
      expect(box(2, F)).toBeNull();
      expect(box(4, F)).toBeNull();
      expect(box(2, A)).not.toBeNull();
      expect(box(4, A)).not.toBeNull();
    });
  });
});
