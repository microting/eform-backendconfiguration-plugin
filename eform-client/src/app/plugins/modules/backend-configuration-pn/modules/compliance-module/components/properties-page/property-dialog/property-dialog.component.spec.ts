import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of} from 'rxjs';
import {applicationLanguagesTranslated} from 'src/app/common/const';
import {AppSettingsStateService} from 'src/app/modules/application-settings/components/store';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {PropertyOverviewRow} from '../../../models/compliance-properties.models';
import {CompliancePropertiesService} from '../../../services/compliance-properties.service';
import {CompliancePropertyDialogComponent} from './property-dialog.component';

const NEW_ROW: PropertyOverviewRow = {
  id: 7, name: 'Hedevej 12, 6600 Vejen', address: 'Hedevej 12, 6600 Vejen', street: 'Hedevej 12', zipCode: '6600',
  city: 'Vejen', chr: '123456', cvr: '12345678', ownerName: 'Hedegård ApS', openTypedAreaCount: 0, typeColours: [],
};
const OLD_ROW: PropertyOverviewRow = {
  id: 3, name: 'Bakkegård', address: 'Bakkevej 1, Grindsted', street: null, zipCode: null, city: null, chr: null,
  cvr: '87654321', ownerName: null, openTypedAreaCount: 0, typeColours: [],
};

describe('CompliancePropertyDialogComponent', () => {
  let fixture: ComponentFixture<CompliancePropertyDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let lookups: Subject<unknown>;
  /** What the usage call answers for the next render; null: it fails. */
  let dialogUsage: {key: string; count: number}[] | null = [];

  async function render(row: PropertyOverviewRow | null): Promise<void> {
    dialogRef = {close: vi.fn()};
    lookups = new Subject();
    service = {
      create: vi.fn(() => of({success: true, message: '', model: {id: 50}})),
      update: vi.fn(() => of({success: true, message: ''})),
      cvrLookup: vi.fn(() => lookups),
      usage: vi.fn(() => of(dialogUsage === null
        ? {success: false, message: 'x'}
        : {success: true, message: '', model: {items: dialogUsage}})),
      delete: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [CompliancePropertyDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {row}},
        {provide: CompliancePropertiesService, useValue: service},
        {provide: AppSettingsStateService, useValue: {
          // Ids differ from the app's positional ids (#8141): mapped by code.
          getLanguages: vi.fn(() => of({success: true, message: '', model: {languages: [
            {id: 11, name: 'Danish', languageCode: 'da', isActive: true},
            {id: 12, name: 'English', languageCode: 'en-US', isActive: true},
            {id: 13, name: 'German', languageCode: 'de-DE', isActive: true},
          ]}})),
        }},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(CompliancePropertyDialogComponent);
    await settle();
    // The postcode table is a lazy import.
    await vi.waitFor(() => expect((fixture.componentInstance as any).postcodes).not.toBeNull());
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  afterEach(() => {
    dialogUsage = [];
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const value = (selector: string) => q<HTMLInputElement>(selector)!.value;

  async function type(selector: string, text: string): Promise<void> {
    const input = q<HTMLInputElement>(selector)!;
    input.value = text;
    input.dispatchEvent(new Event('input'));
    await settle();
  }

  it('Ny ejendom: By from the postcode, an empty Navn shows the address, and the save sends the structured fields', async () => {
    await render(null);
    expect(text('#compliancePropertyDialogTitle')).toBe('Ny ejendom');

    await type('#compliancePropertyStreet', 'Hedevej 12');
    await type('#compliancePropertyZipCode', '6600');
    expect(value('#compliancePropertyCity')).toBe('Vejen');
    expect(value('#compliancePropertyName')).toBe('');
    expect(q<HTMLInputElement>('#compliancePropertyName')!.placeholder).toBe('Hedevej 12, 6600 Vejen');

    // A new postcode replaces the suggested town.
    await type('#compliancePropertyZipCode', '7400');
    expect(value('#compliancePropertyCity')).toBe('Herning');
    expect(q<HTMLInputElement>('#compliancePropertyName')!.placeholder).toBe('Hedevej 12, 7400 Herning');

    await type('#compliancePropertyChr', ' 112233 ');
    q<HTMLButtonElement>('#compliancePropertySaveBtn')!.click();
    await settle();

    const expectedLanguages = applicationLanguagesTranslated
      .map(l => ({da: 11, 'en-US': 12, 'de-DE': 13} as Record<string, number>)[l.locale])
      .filter(id => id !== undefined);
    expect(service.create).toHaveBeenCalledWith({
      street: 'Hedevej 12', zipCode: '7400', city: 'Herning', name: '', chr: '112233',
      cvr: null, ownerName: null, languageIds: expectedLanguages,
    });
    expect(dialogRef.close).toHaveBeenCalledWith({savedId: 50});
  });

  it('keeps a typed town and a typed name', async () => {
    await render(null);
    await type('#compliancePropertyCity', 'Askov');
    await type('#compliancePropertyZipCode', '6600');
    expect(value('#compliancePropertyCity')).toBe('Askov');

    await type('#compliancePropertyName', 'Hedegård');
    await type('#compliancePropertyStreet', 'Hedevej 14');
    expect(value('#compliancePropertyName')).toBe('Hedegård');
  });

  it('shows the field errors and sends nothing while a required field is missing', async () => {
    await render(null);
    await type('#compliancePropertyZipCode', '66');
    q<HTMLButtonElement>('#compliancePropertySaveBtn')!.click();
    await settle();

    expect(text('#compliancePropertyStreetError')).toBe('Skriv vej og nr.');
    expect(text('#compliancePropertyZipCodeError')).toBe('Fire cifre.');
    expect(text('#compliancePropertyCityError')).toBe('Skriv byen.');
    expect(service.create).not.toHaveBeenCalled();
  });

  it('prefills an empty Ejer from the CVR lookup, but never over a typed owner', async () => {
    await render(null);
    await type('#compliancePropertyCvr', '1234567');
    expect(service.cvrLookup).not.toHaveBeenCalled();

    await type('#compliancePropertyCvr', '12345678');
    expect(service.cvrLookup).toHaveBeenCalledWith('12345678');
    expect(text('#compliancePropertyOwnerLookup')).toBe('Henter ejer fra CVR … (gem virker også uden)');
    lookups.next({success: true, message: '', model: {ownerName: 'Hedegård ApS'}});
    lookups.complete();
    await settle();
    expect(value('#compliancePropertyOwner')).toBe('Hedegård ApS');
    expect(q('#compliancePropertyOwnerLookup')).toBeNull();
  });

  it('drops a lookup answer when the owner was typed meanwhile, and a failed lookup leaves Ejer empty', async () => {
    await render(null);
    await type('#compliancePropertyCvr', '12345678');
    await type('#compliancePropertyOwner', 'Min egen ejer');
    lookups.next({success: true, message: '', model: {ownerName: 'Hedegård ApS'}});
    await settle();
    expect(value('#compliancePropertyOwner')).toBe('Min egen ejer');

    await type('#compliancePropertyOwner', '');
    lookups.error(new Error('timeout'));
    await settle();
    expect(value('#compliancePropertyOwner')).toBe('');
    expect(q<HTMLButtonElement>('#compliancePropertySaveBtn')!.disabled).toBe(false);
  });

  it('Redigér of a new row: Navn named by its address opens empty, so the name follows the address', async () => {
    await render(NEW_ROW);
    expect(text('#compliancePropertyDialogTitle')).toBe('Redigér ejendom');
    expect(text('#compliancePropertyDialogNote')).toBe('Medarbejdere med adgang til ejendommen beholder adgangen.');

    expect(value('#compliancePropertyName')).toBe('');
    await type('#compliancePropertyStreet', 'Hedevej 14');
    expect(q<HTMLInputElement>('#compliancePropertyName')!.placeholder).toBe('Hedevej 14, 6600 Vejen');
    q<HTMLButtonElement>('#compliancePropertySaveBtn')!.click();
    await settle();

    expect(service.update).toHaveBeenCalledWith(7, expect.objectContaining({
      street: 'Hedevej 14', name: '', chr: '123456', cvr: '12345678', ownerName: 'Hedegård ApS',
    }));
    expect(dialogRef.close).toHaveBeenCalledWith({savedId: 7});
  });

  it('Redigér of an old row: the free address opens in Vej og nr. and the name is kept', async () => {
    await render(OLD_ROW);
    expect(value('#compliancePropertyStreet')).toBe('Bakkevej 1, Grindsted');
    expect(value('#compliancePropertyZipCode')).toBe('');

    await type('#compliancePropertyStreet', 'Bakkevej 1');
    await type('#compliancePropertyZipCode', '7200');
    expect(value('#compliancePropertyCity')).toBe('Grindsted');
    expect(value('#compliancePropertyName')).toBe('Bakkegård');
  });

  it('keeps the dialog open with the server\'s reason on a refusal', async () => {
    await render(NEW_ROW);
    service.update.mockReturnValueOnce(of({success: false, message: 'Ejendommen findes allerede'}));
    q<HTMLButtonElement>('#compliancePropertySaveBtn')!.click();
    await settle();

    expect(text('#compliancePropertyDialogError')).toBe('Ejendommen findes allerede');
    expect(dialogRef.close).not.toHaveBeenCalled();
  });

  it('Ny ejendom has no "Slet ejendom" and asks nothing about use', async () => {
    await render(null);
    expect(q('#compliancePropertyDeleteBtn')).toBeNull();
    expect(service.usage).not.toHaveBeenCalled();
  });

  it('Slet ejendom is off, with the reason, while anything uses the property', async () => {
    dialogUsage = [{key: 'workers', count: 2}, {key: 'areas', count: 1}];
    await render(NEW_ROW);

    expect(service.usage).toHaveBeenCalledWith(7);
    expect(q<HTMLButtonElement>('#compliancePropertyDeleteBtn')!.disabled).toBe(true);
    expect(text('#compliancePropertyDeleteBlocked'))
      .toBe('Ejendommen er i brug og kan ikke slettes: Medarbejdere (2), Områder og steder (1).');
  });

  it('Slet ejendom stays off when the use could not be read', async () => {
    dialogUsage = null;
    await render(NEW_ROW);

    expect(q<HTMLButtonElement>('#compliancePropertyDeleteBtn')!.disabled).toBe(true);
    expect(text('#compliancePropertyDeleteBlocked')).toBe('Kunne ikke tjekke, om ejendommen er i brug');
  });

  it('Slet ejendom of an unused property confirms inline, Fortryd backs out, Slet deletes and closes', async () => {
    await render(NEW_ROW);
    expect(q('#compliancePropertyDeleteBlocked')).toBeNull();

    q<HTMLButtonElement>('#compliancePropertyDeleteBtn')!.click();
    await settle();
    expect(text('#compliancePropertyDeleteConfirm')).toContain('Slet Hedevej 12, 6600 Vejen?');
    q<HTMLButtonElement>('#compliancePropertyDeleteUndoBtn')!.click();
    await settle();
    expect(q('#compliancePropertyDeleteConfirm')).toBeNull();
    expect(service.delete).not.toHaveBeenCalled();

    q<HTMLButtonElement>('#compliancePropertyDeleteBtn')!.click();
    await settle();
    q<HTMLButtonElement>('#compliancePropertyDeleteConfirmBtn')!.click();
    await settle();
    expect(service.delete).toHaveBeenCalledWith(7);
    expect(dialogRef.close).toHaveBeenCalledWith({deletedId: 7});
  });

  it('a delete the server refuses keeps the dialog open with its reason', async () => {
    await render(NEW_ROW);
    service.delete.mockReturnValueOnce(of({success: false, message: 'Ejendommen er i brug og kan ikke slettes.'}));
    q<HTMLButtonElement>('#compliancePropertyDeleteBtn')!.click();
    await settle();
    q<HTMLButtonElement>('#compliancePropertyDeleteConfirmBtn')!.click();
    await settle();

    expect(text('#compliancePropertyDialogError')).toBe('Ejendommen er i brug og kan ikke slettes.');
    expect(q('#compliancePropertyDeleteConfirm')).toBeNull();
    expect(dialogRef.close).not.toHaveBeenCalled();
  });
});
