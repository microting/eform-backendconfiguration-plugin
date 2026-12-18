import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {HttpErrorResponse} from '@angular/common/http';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  LocationModule,
  PropertyLocationKind,
  PropertyLocationModel,
} from '../../models/compliance-locations.models';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceLocationsDialogComponent} from './locations-dialog.component';

function place(id: number, kind: PropertyLocationKind, name: string, children: PropertyLocationModel[] = [],
               liveControlCount = 0, parentId: number | null = null): PropertyLocationModel {
  return {id, parentId, kind, name, sortOrder: id, modules: [LocationModule.Compliance], liveControlCount, children};
}

const TREE: PropertyLocationModel[] = [
  place(1, PropertyLocationKind.Stable, 'Stald 1', [
    place(2, PropertyLocationKind.Room, 'Rum A', [], 1, 1),
    place(3, PropertyLocationKind.Room, 'Rum B', [], 0, 1),
  ]),
  place(4, PropertyLocationKind.Outdoor, 'Tank 1'),
];

describe('ComplianceLocationsDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceLocationsDialogComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    dialogRef = {close: vi.fn()};
    service = {
      getTree: vi.fn(() => of({success: true, message: '', model: structuredClone(TREE)})),
      create: vi.fn(() => of({success: true, message: '', model: 20})),
      update: vi.fn(() => of({success: true, message: ''})),
      delete: vi.fn(() => of({success: true, message: ''})),
      getTankNames: vi.fn(() => of({success: true, message: '', model: ['Tank 2', 'Tank 3']})),
      importTanks: vi.fn(() => of({success: true, message: '', model: 1})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceLocationsDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceLocationsService, useValue: service},
        {provide: MatDialogRef, useValue: dialogRef},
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

  function click(selector: string): void {
    q<HTMLButtonElement>(selector)!.click();
    detectChanges(fixture);
  }

  function type(selector: string, value: string): void {
    const input = q<HTMLInputElement | HTMLSelectElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event(input instanceof HTMLSelectElement ? 'change' : 'input'));
    detectChanges(fixture);
  }

  it('builds a nested tree of Stald, Rum and Udendørs and asks "Luk kontrollerne på stedet?" before deleting a place with controls',
    async () => {
      await render();

      expect(service.getTree).toHaveBeenCalledWith(11);
      expect(text('#complianceLocationsTitle')).toBe('Områder');
      const rows = Array.from(fixture.nativeElement.querySelectorAll('[data-location-id]')) as HTMLElement[];
      expect(rows.map(r => [r.dataset.depth, r.querySelector('.location-kind')!.textContent!.trim(),
        r.querySelector('.location-name')!.textContent!.trim()])).toEqual([
        ['0', 'Stald', 'Stald 1'],
        ['1', 'Rum', 'Rum A'],
        ['1', 'Rum', 'Rum B'],
        ['0', 'Udendørs', 'Tank 1'],
      ]);

      // A place with no controls (and none below) is deleted at once.
      click('#complianceLocationDelete-3');
      expect(service.delete).toHaveBeenLastCalledWith(3, false);

      // A place with controls on it, or below it, asks first and closes them.
      click('#complianceLocationDelete-1');
      expect(service.delete).toHaveBeenCalledTimes(1);
      expect(text('#complianceLocationCloseConfirm')).toContain('Luk kontrollerne på stedet?');
      click('#complianceLocationCloseConfirmBtn');
      expect(service.delete).toHaveBeenLastCalledWith(1, true);
      expect(q('#complianceLocationCloseConfirm')).toBeNull();

      // The server's 409 (controls the tree did not show yet) asks the same question.
      service.delete.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
        status: 409, error: {success: false, message: 'Luk kontrollerne på stedet?'},
      })));
      click('#complianceLocationDelete-4');
      expect(text('#complianceLocationCloseConfirm')).toContain('Luk kontrollerne på stedet?');

      // "+ Nyt sted" at the top, and a place below another one.
      click('#complianceLocationNewBtn');
      expect(text('#complianceLocationNewBtn')).toBe('+ Nyt sted');
      type('#complianceLocationKind', String(PropertyLocationKind.Outdoor));
      type('#complianceLocationName', 'Mødding');
      click('#complianceLocationSaveBtn');
      expect(service.create).toHaveBeenLastCalledWith(11,
        {parentId: null, kind: PropertyLocationKind.Outdoor, name: 'Mødding'});

      click('#complianceLocationAddChild-1');
      type('#complianceLocationKind', String(PropertyLocationKind.Room));
      type('#complianceLocationName', 'Rum C');
      click('#complianceLocationSaveBtn');
      expect(service.create).toHaveBeenLastCalledWith(11, {parentId: 1, kind: PropertyLocationKind.Room, name: 'Rum C'});
    });

  it('offers the tank names from Hent gyllebeholdere and imports the chosen ones', async () => {
    await render();

    expect(text('#complianceLocationTanksBtn')).toBe('Hent gyllebeholdere');
    click('#complianceLocationTanksBtn');
    expect(service.getTankNames).toHaveBeenCalledWith(11);
    const labels = Array.from(fixture.nativeElement.querySelectorAll('#complianceLocationTanks label'))
      .map((l: any) => l.textContent.trim());
    expect(labels).toEqual(['Tank 2', 'Tank 3']);
    expect(q<HTMLButtonElement>('#complianceLocationTanksImportBtn')!.disabled).toBe(true);

    click('#complianceLocationTank-1');
    click('#complianceLocationTanksImportBtn');
    expect(service.importTanks).toHaveBeenCalledWith(11, ['Tank 3']);
    expect(q('#complianceLocationTanks')).toBeNull();
    expect(service.getTree).toHaveBeenCalledTimes(2);

    click('#complianceLocationsCloseBtn');
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  // The global `.flex-column` (styles.scss) sets `flex: 1 0 0`; on mat-dialog-content, a scrolling flex item of the
  // dialog surface, that collapses the body to 0 px (zn shard: an empty dialog). The column lives one level down.
  it('keeps flex-column off mat-dialog-content, so the body is not collapsed to 0 px', async () => {
    await render();
    const content = q<HTMLElement>('[mat-dialog-content]')!;
    expect(content).not.toBeNull();
    expect(content.classList.contains('flex-column')).toBe(false);
    expect(Array.from(content.children).some(child => child.classList.contains('flex-column')), 'the inner column')
      .toBe(true);
  });
});
