import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIcon} from '@angular/material/icon';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {
  MiljoetilsynPropertyRow,
  MiljoetilsynStatusFilter,
} from '../../models/compliance-miljoetilsyn.models';
import {addressUnderName} from '../../models/compliance-properties.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';

/** Egenkontrol › Program, where "← Program" goes. */
export const PROGRAM_URL = `${COMPLIANCE_MODULE_URL}/program`;
/** The Miljøtilsyn property list (this page) and its step 1. */
export const MILJOETILSYN_URL = `${PROGRAM_URL}/miljoetilsyn`;
export const MILJOETILSYN_SETUP_URL = `${MILJOETILSYN_URL}/setup`;

export const MILJOETILSYN_LOAD_ERROR = 'Compliance miljoetilsyn: The properties could not be loaded';

/** One postcode of the "Alle postnumre (n)" select, with its town and the number of properties. */
export interface MiljoetilsynZip {
  zip: string;
  city: string | null;
  count: number;
}

/**
 * "Egenkontrol › Program › Miljøtilsyn" (E3, spec section 5): the properties with what their Miljøtilsyn setup holds
 * (Kontrolplan, Miljøteknologi, Gyllebeholdere, Staldafsnit) and "Ikke opsat" / "Opsat". Search, postcode and status
 * filter the list in the page, as Skallen does; "Opsæt valgte" opens step 1 with the ticked properties.
 */
@Component({
  selector: 'app-compliance-miljoetilsyn-page',
  imports: [FormsModule, MatIcon, TranslatePipe],
  templateUrl: './miljoetilsyn-page.component.html',
})
export class ComplianceMiljoetilsynPageComponent implements OnInit {
  private service = inject(ComplianceMiljoetilsynService);
  private router = inject(Router);

  readonly addressUnder = addressUnderName;

  rows: MiljoetilsynPropertyRow[] = [];
  zipCodes: MiljoetilsynZip[] = [];
  setPublished = true;
  loaded = false;
  error: string | null = null;

  search = '';
  zip: string | null = null;
  status: MiljoetilsynStatusFilter = 'all';
  selected = new Set<number>();

  ngOnInit(): void {
    this.service.properties().pipe(requireSuccess()).subscribe({
      next: result => {
        this.rows = result.model?.items ?? [];
        this.setPublished = result.model?.setPublished ?? false;
        this.zipCodes = zipCodesOf(this.rows);
        this.loaded = true;
      },
      error: e => this.error = complianceErrorText(e, MILJOETILSYN_LOAD_ERROR),
    });
  }

  /** The rows the filters let through, in the server's order (by name). */
  get shown(): MiljoetilsynPropertyRow[] {
    const search = this.search.trim().toLocaleLowerCase('da');
    return this.rows.filter(row =>
      (this.status === 'all' || (this.status === 'setUp') === row.isSetUp)
      && (this.zip === null || row.zipCode?.trim() === this.zip)
      && (!search || [row.name, row.address, row.chr, row.cvr, row.ownerName, row.zipCode, row.city]
        .some(x => x?.toLocaleLowerCase('da').includes(search))));
  }

  get allShownSelected(): boolean {
    const shown = this.shown;
    return shown.length > 0 && shown.every(x => this.selected.has(x.id));
  }

  get someShownSelected(): boolean {
    return !this.allShownSelected && this.shown.some(x => this.selected.has(x.id));
  }

  toggle(row: MiljoetilsynPropertyRow, on: boolean): void {
    if (on) {
      this.selected.add(row.id);
    } else {
      this.selected.delete(row.id);
    }
  }

  toggleAllShown(on: boolean): void {
    for (const row of this.shown) {
      this.toggle(row, on);
    }
  }

  /** "‹postnr.› ‹by› (n)" in the postcode select. */
  tankKey(row: MiljoetilsynPropertyRow): string {
    return row.tankCount === 1 ? 'Compliance miljoetilsyn: 1 tank' : 'Compliance miljoetilsyn: {{count}} tanks';
  }

  zipLabel(zip: MiljoetilsynZip): string {
    return [zip.zip, zip.city].filter(x => !!x).join(' ') + ` (${zip.count})`;
  }

  /** "Opsæt valgte": step 1 with the ticked properties in list order. */
  setUpSelected(): void {
    const ids = this.rows.filter(x => this.selected.has(x.id)).map(x => x.id);
    if (ids.length) {
      this.router.navigate([MILJOETILSYN_SETUP_URL], {queryParams: {propertyIds: ids.join(',')}});
    }
  }

  backToProgram(event: Event): void {
    event.preventDefault();
    this.router.navigate([PROGRAM_URL]);
  }
}

/** The postcodes of the rows, by postcode, each with the first town named for it. */
export function zipCodesOf(rows: MiljoetilsynPropertyRow[]): MiljoetilsynZip[] {
  const byZip = new Map<string, MiljoetilsynZip>();
  for (const row of rows) {
    const zip = row.zipCode?.trim();
    if (!zip) {
      continue;
    }
    const entry = byZip.get(zip) ?? {zip, city: null, count: 0};
    entry.city ??= row.city?.trim() || null;
    entry.count++;
    byZip.set(zip, entry);
  }
  return [...byZip.values()].sort((a, b) => a.zip.localeCompare(b.zip, 'da'));
}
