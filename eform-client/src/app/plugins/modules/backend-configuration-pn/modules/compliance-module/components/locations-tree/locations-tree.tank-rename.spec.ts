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
import {ComplianceLocationsTreeComponent} from './locations-tree.component';

const C = LocationModule.Compliance;
const F = LocationModule.TankTasks;

function area(id: number, name: string, modules: LocationModule[], kind: PropertyLocationKind): PropertyLocationModel {
  return {id, parentId: null, kind, name, sortOrder: id, modules, allowedModules: [C, F], liveControlCount: 0,
    children: []};
}

/**
 * While the shared areas switch is on, a slurry tank's area asks before its rename ("Opgaven '<navn>' omdøbes også for
 * medarbejderne"); other areas, and every area while the switch is off, do not.
 */
describe('ComplianceLocationsTreeComponent rename of a tank area', () => {
  let fixture: ComponentFixture<ComplianceLocationsTreeComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  beforeEach(() => {
    const tree = [
      area(1, 'Gylletank 1', [C, F], PropertyLocationKind.Outdoor),
      area(2, 'Stald 1', [C], PropertyLocationKind.Stable),
    ];
    service = {
      getTree: vi.fn(() => of({success: true, message: '', model: structuredClone(tree)})),
      update: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceLocationsTreeComponent, TranslateModule.forRoot()],
      providers: [{provide: ComplianceLocationsService, useValue: service}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  /** The shared areas switch is on unless a test says otherwise: only then does a tank's rename ask. */
  async function render(sharedAreasOn = true): Promise<void> {
    fixture = TestBed.createComponent(ComplianceLocationsTreeComponent);
    fixture.componentRef.setInput('propertyId', 11);
    fixture.componentRef.setInput('sharedAreasOn', sharedAreasOn);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  async function rename(id: number, name: string): Promise<void> {
    q<HTMLButtonElement>(`#complianceLocationEdit-${id}`)!.click();
    detectChanges(fixture);
    await fixture.whenStable();
    const input = q<HTMLInputElement>(`#complianceLocationEditName-${id}`)!;
    input.value = name;
    input.dispatchEvent(new Event('input'));
    detectChanges(fixture);
    q<HTMLButtonElement>(`#complianceLocationEditSave-${id}`)!.click();
    detectChanges(fixture);
  }

  it('asks "Opgaven \'Gylletank 1\' omdøbes også for medarbejderne" and sends nothing yet', async () => {
    await render();
    await rename(1, 'Gylletank Nord');

    expect(text('#confirmTaskRenameText')).toBe('Opgaven \'Gylletank 1\' omdøbes også for medarbejderne');
    expect(text('#confirmTaskRenameCancel')).toBe('Annullér');
    expect(text('#confirmTaskRenameConfirm')).toBe('Omdøb');
    expect(q('#confirmTaskRenameDialog')!.getAttribute('role')).toBe('alertdialog');
    expect(service.update).not.toHaveBeenCalled();
  });

  it('"Annullér" sends nothing and leaves the name field open', async () => {
    await render();
    await rename(1, 'Gylletank Nord');
    q<HTMLButtonElement>('#confirmTaskRenameCancel')!.click();
    detectChanges(fixture);

    expect(q('#confirmTaskRenameDialog')).toBeNull();
    expect(service.update).not.toHaveBeenCalled();
    expect(q('#complianceLocationEditName-1')).not.toBeNull();
  });

  it('"Omdøb" sends the rename with confirmTaskRename true', async () => {
    await render();
    await rename(1, 'Gylletank Nord');
    q<HTMLButtonElement>('#confirmTaskRenameConfirm')!.click();
    detectChanges(fixture);

    expect(service.update.mock.calls).toEqual([
      [1, {parentId: null, name: 'Gylletank Nord', sortOrder: 1, confirmTaskRename: true}],
    ]);
    expect(q('#confirmTaskRenameDialog')).toBeNull();
  });

  it('does not ask when the tank area keeps its name', async () => {
    await render();
    await rename(1, 'Gylletank 1');

    expect(q('#confirmTaskRenameDialog')).toBeNull();
    expect(service.update.mock.calls).toEqual([[1, {parentId: null, name: 'Gylletank 1', sortOrder: 1}]]);
  });

  it('switch off: a tank area renames at once, with the plain body (no confirm, no confirmTaskRename)', async () => {
    await render(false);
    await rename(1, 'Gylletank Nord');

    expect(q('#confirmTaskRenameDialog')).toBeNull();
    expect(service.update.mock.calls).toEqual([[1, {parentId: null, name: 'Gylletank Nord', sortOrder: 1}]]);
    expect(Object.keys(service.update.mock.calls[0][1])).toEqual(['parentId', 'name', 'sortOrder']);
  });

  it('switch not given (the default): a tank area does not ask either', async () => {
    fixture = TestBed.createComponent(ComplianceLocationsTreeComponent);
    fixture.componentRef.setInput('propertyId', 11);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
    await rename(1, 'Gylletank Nord');

    expect(q('#confirmTaskRenameDialog')).toBeNull();
    expect(service.update.mock.calls).toEqual([[1, {parentId: null, name: 'Gylletank Nord', sortOrder: 1}]]);
  });

  it('renames any other area at once, with the request as before (no confirmTaskRename)', async () => {
    await render();
    await rename(2, 'Stald Syd');

    expect(q('#confirmTaskRenameDialog')).toBeNull();
    expect(service.update.mock.calls).toEqual([[2, {parentId: null, name: 'Stald Syd', sortOrder: 2}]]);
    expect(Object.keys(service.update.mock.calls[0][1])).toEqual(['parentId', 'name', 'sortOrder']);
  });
});
