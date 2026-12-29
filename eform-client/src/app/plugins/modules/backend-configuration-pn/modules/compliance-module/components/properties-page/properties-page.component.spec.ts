import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {PropertyOverviewModel, PropertyOverviewRow} from '../../models/compliance-properties.models';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {
  CompliancePropertiesPageComponent,
  PROPERTIES_SEARCH_DEBOUNCE_MS,
  PROPERTY_SETUP_URL,
} from './properties-page.component';
import {CompliancePropertyDialogComponent} from './property-dialog/property-dialog.component';

const NEW_ROW: PropertyOverviewRow = {
  id: 7, name: 'Hedevej 12, 6600 Vejen', address: 'Hedevej 12, 6600 Vejen', street: 'Hedevej 12', zipCode: '6600',
  city: 'Vejen', chr: '123456', cvr: '12345678', ownerName: 'Hedegård ApS', openTypedAreaCount: 7,
  typeColours: ['#ff0000', null, '#00ff00', '#0000ff', '#ffff00'],
};
const OLD_ROW: PropertyOverviewRow = {
  id: 3, name: 'Bakkegård', address: 'Bakkevej 1, Grindsted', street: null, zipCode: null, city: null, chr: null,
  cvr: '87654321', ownerName: null, openTypedAreaCount: 0, typeColours: [],
};

function model(items: PropertyOverviewRow[], total = 2): PropertyOverviewModel {
  return {total, zipCodes: [{zip: '6600', city: 'Vejen', count: 1}], items: structuredClone(items)};
}

describe('CompliancePropertiesPageComponent', () => {
  let fixture: ComponentFixture<CompliancePropertiesPageComponent>;
  let service: {list: ReturnType<typeof vi.fn>};
  let dialog: {open: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};
  let dialogResults: unknown[];

  beforeEach(() => {
    dialogResults = [];
    service = {list: vi.fn(() => of({success: true, message: '', model: model([NEW_ROW, OLD_ROW])}))};
    dialog = {open: vi.fn(() => ({afterClosed: () => of(dialogResults.shift())}))};
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [CompliancePropertiesPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: CompliancePropertiesService, useValue: service},
        {provide: MatDialog, useValue: dialog},
        {provide: Router, useValue: router},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    vi.spyOn(MatTooltip.prototype, 'show').mockImplementation(() => undefined);
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(CompliancePropertiesPageComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  /** A cell's text nodes joined by spaces: Angular drops the whitespace between elements. */
  const textParts = (node: Node): string[] => node.nodeType === Node.TEXT_NODE
    ? [node.textContent ?? '']
    : Array.from(node.childNodes).flatMap(textParts);
  const cells = () => Array.from(fixture.nativeElement.querySelectorAll('#compliancePropertiesTable tbody tr'))
    .map((tr: any) => Array.from(tr.querySelectorAll('td')).slice(0, -1)
      .map(td => textParts(td as Node).join(' ').trim().replace(/\s+/g, ' ')));

  it('shows the columns of the spec, "–" for what an old row lacks, and "Viser x af y"', async () => {
    await render();

    expect(service.list).toHaveBeenCalledWith({search: '', zip: null});
    expect(text('#compliancePropertiesTitle')).toBe('Ejendomme');
    expect(text('#compliancePropertiesShowing')).toBe('Viser 2 af 2 ejendomme');
    // The header text without the sort arrow's ligature.
    const headers = Array.from(fixture.nativeElement.querySelectorAll('#compliancePropertiesTable th'))
      .map((th: any) => {
        const copy = th.cloneNode(true) as HTMLElement;
        copy.querySelectorAll('mat-icon').forEach(icon => icon.remove());
        return copy.textContent!.trim();
      }).filter(x => x);
    expect(headers).toEqual(['Ejendom', 'Postnr. og by', 'Områder', 'CHR-nr.', 'CVR-nr.', 'Ejer (organisation)']);
    expect(cells()).toEqual([
      ['Hedevej 12, 6600 Vejen', '6600 Vejen', '7 områder', '123456', '12345678', 'Hedegård ApS'],
      ['Bakkegård Bakkevej 1, Grindsted', '–', '+ Tilføj områder', '–', '87654321', '–'],
    ]);
    // The address under the name only when it differs from it.
    expect(fixture.nativeElement.querySelectorAll('.compliancePropertyAddress').length).toBe(1);
    // One dot per area for up to five areas; a type without a colour gets the outline colour.
    const dots = Array.from(q('#compliancePropertyAreas-0')!.querySelectorAll('.compliancePropertyAreaDot')) as HTMLElement[];
    expect(dots.length).toBe(5);
    expect(dots[1].style.background).toContain('var(--md-outline)');
  });

  it('lists the postcodes with their towns and filters by one', async () => {
    await render();
    const select = q<HTMLSelectElement>('#compliancePropertiesZip')!;
    expect(Array.from(select.options).map(o => o.textContent!.trim())).toEqual(['Alle postnumre (2)', '6600 Vejen (1)']);

    select.value = select.options[1].value;
    select.dispatchEvent(new Event('change'));
    await settle();

    expect(service.list).toHaveBeenLastCalledWith({search: '', zip: '6600'});
  });

  it('searches after the debounce, once per changed text', async () => {
    vi.useFakeTimers();
    await render();
    const input = q<HTMLInputElement>('#compliancePropertiesSearch')!;
    expect(input.placeholder).toBe('Søg adresse, CHR eller CVR');

    input.value = 'Hedegård';
    input.dispatchEvent(new Event('input'));
    vi.advanceTimersByTime(PROPERTIES_SEARCH_DEBOUNCE_MS);
    await settle();
    input.value = 'Hedegård ';
    input.dispatchEvent(new Event('input'));
    vi.advanceTimersByTime(PROPERTIES_SEARCH_DEBOUNCE_MS);
    await settle();

    expect(service.list.mock.calls.map(c => c[0].search)).toEqual(['', 'Hedegård']);
  });

  it('opens the card from the name and the areas, and Opsætning from "+ Tilføj områder"', async () => {
    await render();

    q<HTMLAnchorElement>('#compliancePropertyName-0')!.click();
    q<HTMLAnchorElement>('#compliancePropertyAreas-0')!.click();
    q<HTMLAnchorElement>('#compliancePropertyAddAreas-1')!.click();

    expect(router.navigate.mock.calls).toEqual([
      [[COMPLIANCE_MODULE_URL, 'properties', 7]],
      [[COMPLIANCE_MODULE_URL, 'properties', 7]],
      [[PROPERTY_SETUP_URL]],
    ]);
    expect(PROPERTY_SETUP_URL).toBe(`${COMPLIANCE_MODULE_URL}/properties/setup`);
  });

  it('opens Ny ejendom and Redigér ejendom, and reloads only after a save', async () => {
    await render();
    dialogResults.push(undefined, {savedId: 7});

    q<HTMLButtonElement>('#compliancePropertiesCreate')!.click();
    await settle();
    expect(dialog.open).toHaveBeenLastCalledWith(CompliancePropertyDialogComponent,
      expect.objectContaining({data: {row: null}}));
    expect(service.list).toHaveBeenCalledTimes(1);

    q<HTMLButtonElement>('#compliancePropertyEdit-0')!.click();
    await settle();
    expect(dialog.open.mock.calls[1][1].data.row.id).toBe(7);
    expect(service.list).toHaveBeenCalledTimes(2);
  });

  it('has no module tabs: Ejendomme is a menu entry of its own', async () => {
    await render();
    expect(q('#complianceModuleTabs')).toBeNull();
  });

  it('tells an empty tenant to use Ny ejendom, and a search without hits that nothing matches', async () => {
    service.list.mockReturnValueOnce(of({success: true, message: '', model: model([], 0)}));
    await render();
    expect(text('#compliancePropertiesEmpty')).toBe('Der er ingen ejendomme endnu. Brug Ny ejendom.');

    service.list.mockReturnValueOnce(of({success: true, message: '', model: model([], 2)}));
    fixture.componentInstance.onZipChange('9999');
    await settle();
    expect(text('#compliancePropertiesEmpty')).toBe('Ingen ejendomme matcher.');
  });

  it('shows the load error when the list does not arrive', async () => {
    service.list.mockReturnValueOnce(of({success: false, message: ''}));
    await render();
    expect(text('#compliancePropertiesError')).toBe('Ejendommene kunne ikke indlæses.');
  });
  it('EM-1: the search, the postcodes and "Viser x af y" stand in one row without labels', async () => {
    await render();
    const filters = q('#compliancePropertiesFilters')!;
    expect(filters.querySelectorAll('label').length).toBe(0);
    expect(q('#compliancePropertiesSearch')!.getAttribute('aria-label')).toBe('Søg');
    expect(q('#compliancePropertiesZip')!.getAttribute('aria-label')).toBe('Postnr.');
    expect(q('#compliancePropertiesShowing')!.parentElement).toBe(filters);
  });

  it('EM-1: Ejendom is sorted A–Å as the server sends it, and its header turns the order around', async () => {
    service.list.mockImplementation(() => of({success: true, message: '', model: model([OLD_ROW, NEW_ROW])}));
    await render();
    const ids = () => Array.from(fixture.nativeElement.querySelectorAll('#compliancePropertiesTable tbody tr'))
      .map((tr: any) => Number(tr.dataset.propertyId));
    const sortHeader = () => q('#compliancePropertiesSortName')!.closest('th')!;
    expect(ids()).toEqual([3, 7]);
    expect(sortHeader().getAttribute('aria-sort')).toBe('ascending');
    expect(text('#compliancePropertiesSortName mat-icon')).toBe('arrow_upward');

    q<HTMLButtonElement>('#compliancePropertiesSortName')!.click();
    await settle();
    expect(ids()).toEqual([7, 3]);
    expect(sortHeader().getAttribute('aria-sort')).toBe('descending');
    expect(text('#compliancePropertiesSortName mat-icon')).toBe('arrow_downward');

    // A reload keeps the order the header asked for.
    fixture.componentInstance.onZipChange(null);
    await settle();
    expect(ids()).toEqual([7, 3]);
  });

  it('EM-1: the name is bold text, not a link; the whole row opens the card, Enter on the name too', async () => {
    await render();
    const name = q('#compliancePropertyName-1')!;
    expect(name.tagName).toBe('B');
    expect(name.closest('a')).toBeNull();

    (fixture.nativeElement.querySelector('tr[data-property-id="3"] .compliancePropertyChr') as HTMLElement).click();
    name.dispatchEvent(new KeyboardEvent('keydown', {key: 'Enter'}));
    expect(router.navigate.mock.calls).toEqual([
      [[COMPLIANCE_MODULE_URL, 'properties', 3]],
      [[COMPLIANCE_MODULE_URL, 'properties', 3]],
    ]);
  });

  it('EM-1: Redigér and "+ Tilføj områder" do only their own thing, not the row\'s', async () => {
    await render();
    dialogResults.push(undefined);
    q<HTMLButtonElement>('#compliancePropertyEdit-1')!.click();
    q<HTMLAnchorElement>('#compliancePropertyAddAreas-1')!.click();
    await settle();
    expect(dialog.open).toHaveBeenCalledTimes(1);
    expect(router.navigate.mock.calls).toEqual([[[PROPERTY_SETUP_URL]]]);
  });
});
