import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  LocationModule,
  PropertyLocationKind,
  PropertyLocationModel,
} from '../../models/compliance-locations.models';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceLocationsDialogComponent} from './locations-dialog.component';

const C = LocationModule.Compliance;
const T = LocationModule.TailBite;

function area(id: number, name: string, modules: LocationModule[], allowedModules?: LocationModule[],
              kind = PropertyLocationKind.Stable, children: PropertyLocationModel[] = []): PropertyLocationModel {
  return {id, parentId: null, kind, name, sortOrder: id, modules, allowedModules, liveControlCount: 0, children};
}

describe('ComplianceLocationsDialogComponent "Bruges i"', () => {
  let fixture: ComponentFixture<ComplianceLocationsDialogComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let tree: PropertyLocationModel[];

  beforeEach(() => {
    tree = [
      area(1, 'Stald 1', [C], [C, T]),
      area(2, 'Halebid-stald', [T], [C, T]),
      area(3, 'Rum A', [C], [C], PropertyLocationKind.Room),
    ];
    service = {
      getTree: vi.fn(() => of({success: true, message: '', model: structuredClone(tree)})),
      setModules: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceLocationsDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceLocationsService, useValue: service},
        {provide: MatDialogRef, useValue: {close: vi.fn()}},
        {provide: MAT_DIALOG_DATA, useValue: {propertyId: 11}},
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
    fixture = TestBed.createComponent(ComplianceLocationsDialogComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const box = (id: number, module: LocationModule) =>
    q<HTMLInputElement>(`#complianceLocationModule-${id}-${module}`);

  function toggle(id: number, module: LocationModule): void {
    box(id, module)!.click();
    detectChanges(fixture);
  }

  it('shows a "Bruges i" column header', async () => {
    await render();
    expect(text('#complianceLocationModulesHeader')).toBe('Bruges i');
  });

  it('shows a Halebid-only area beside the Compliance areas, with "Halebid" ticked', async () => {
    await render();
    expect(text('[data-location-id="2"] .location-name')).toBe('Halebid-stald');
    expect(text('[data-location-id="2"] .location-modules')).toContain('Halebid');
    expect(box(2, T)!.checked).toBe(true);
    expect(box(2, C)!.checked).toBe(false);
    expect(box(1, C)!.checked).toBe(true);
  });

  it('ticks Halebid on a stable and calls setModules(1, [Compliance, TailBite]), then reloads', async () => {
    await render();
    toggle(1, T);
    expect(service.setModules).toHaveBeenCalledWith(1, [C, T]);
    expect(service.getTree).toHaveBeenCalledTimes(2);
  });

  it('unticks Compliance and calls setModules(1, [TailBite])', async () => {
    tree[0].modules = [C, T];
    await render();
    toggle(1, C);
    expect(service.setModules).toHaveBeenCalledWith(1, [T]);
  });

  it('disables a module the area may not take (its parent lacks it)', async () => {
    tree[0].modules = [C, T];
    await render();
    expect(box(1, C)!.disabled).toBe(false);
    expect(box(3, T)).toBeNull();
    tree[2].modules = [C, T];
    tree[2].allowedModules = [C];
    await render();
    expect(box(3, T)!.disabled).toBe(true);
    expect(box(3, T)!.checked).toBe(true);
  });

  it('shows the modules as text only when the tree has no allowedModules', async () => {
    tree = [area(1, 'Stald 1', [C, T])];
    await render();
    expect(q('.location-modules input')).toBeNull();
    expect(text('[data-location-id="1"] .location-modules')).toBe('Compliance, Halebid');
  });

  it('shows "Modulet bruger stadig området, så det kan ikke fjernes." on a 409', async () => {
    tree[0].modules = [C, T];
    service.setModules.mockReturnValueOnce(of({success: false, message: 'Modulet bruger stadig området, så det kan ikke fjernes.'}));
    await render();
    toggle(1, C);
    expect(text('#complianceLocationsError')).toBe('Modulet bruger stadig området, så det kan ikke fjernes.');
  });

  it('shows "Et område under dette bruger stadig modulet. Fjern det der først." on a 400', async () => {
    tree[0].modules = [C, T];
    service.setModules.mockReturnValueOnce(of({success: false, message: 'Et område under dette bruger stadig modulet. Fjern det der først.'}));
    await render();
    toggle(1, C);
    expect(text('#complianceLocationsError')).toBe('Et område under dette bruger stadig modulet. Fjern det der først.');
  });

  it('puts the box back as it was after a refused untick, and after a failed request', async () => {
    tree[0].modules = [C, T];
    service.setModules.mockReturnValueOnce(of({success: false, message: 'Modulet bruger stadig området, så det kan ikke fjernes.'}));
    await render();
    toggle(1, C);
    expect(box(1, C)!.checked).toBe(true);
    service.setModules.mockReturnValueOnce(throwError(() => new Error('down')));
    toggle(1, C);
    expect(box(1, C)!.checked).toBe(true);
  });

  it('lists no Adhoc or Flydelag box while the server does not allow them', async () => {
    await render();
    expect(box(1, LocationModule.Adhoc)).toBeNull();
    expect(box(1, LocationModule.TankTasks)).toBeNull();
    expect(text('[data-location-id="1"] .location-modules')).not.toMatch(/Adhoc|Flydelag/);
  });

  it('names the modules in enum order: Compliance, Halebid', async () => {
    tree = [area(1, 'Stald 1', [T, C], [T, C])];
    await render();
    const names = Array.from(fixture.nativeElement.querySelectorAll('[data-location-id="1"] .location-modules label'))
      .map(l => (l as HTMLElement).textContent!.trim());
    expect(names).toEqual(['Compliance', 'Halebid']);
  });

  it('sends one setModules request when a box is clicked twice while busy', async () => {
    const pending = new Subject<{success: boolean; message: string}>();
    service.setModules.mockReturnValueOnce(pending);
    await render();
    toggle(1, T);
    toggle(1, T);
    toggle(1, C);
    expect(service.setModules).toHaveBeenCalledTimes(1);
    pending.next({success: true, message: ''});
    pending.complete();
    detectChanges(fixture);
    toggle(1, T);
    expect(service.setModules).toHaveBeenCalledTimes(2);
  });

  it('shows the reason of a delete refused with success:false, and does not ask to close the controls', async () => {
    service.delete = vi.fn(() => of({success: false, message: 'Halebid har et åbent udbrud på området.'}));
    await render();
    fixture.componentInstance.askDelete(fixture.componentInstance.rows[0]);
    detectChanges(fixture);
    expect(service.delete).toHaveBeenCalledWith(1, false);
    expect(text('#complianceLocationsError')).toBe('Halebid har et åbent udbrud på området.');
    expect(fixture.componentInstance.closing).toBeNull();
    expect(service.getTree).toHaveBeenCalledTimes(2);
  });

  it('disables the box of the only ticked module, and leaves it alone when clicked', async () => {
    await render();
    expect(box(1, C)!.disabled).toBe(true);
    expect(box(1, T)!.disabled).toBe(false);
    toggle(1, C);
    expect(service.setModules).not.toHaveBeenCalled();
    tree[0].modules = [C, T];
    await render();
    expect(box(1, C)!.disabled).toBe(false);
    expect(box(1, T)!.disabled).toBe(false);
  });
});
