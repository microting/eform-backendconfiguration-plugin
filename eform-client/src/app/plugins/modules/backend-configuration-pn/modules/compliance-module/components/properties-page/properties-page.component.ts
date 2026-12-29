import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Subject, Subscription, catchError, debounceTime, of, switchMap} from 'rxjs';
import {
  PropertyOverviewRow,
  PropertyZipCodeModel,
  addressUnderName,
  zipCityText,
} from '../../models/compliance-properties.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {
  CompliancePropertyDialogComponent,
  PropertyDialogData,
  PropertyDialogResult,
} from './property-dialog/property-dialog.component';

export const PROPERTIES_SEARCH_DEBOUNCE_MS = 300;

/** Shown when the list did not arrive (a refusal without a reason, or no answer at all). */
export const PROPERTIES_LOAD_ERROR = 'Compliance properties: The properties could not be loaded';

/** The card (R6) and the matrix (R5) are their own routes; the overview only links to them. */
export const PROPERTY_SETUP_URL = `${COMPLIANCE_MODULE_URL}/properties/setup`;

/**
 * "Ejendomme › Oversigt" of Compliance (ny) (spec R7): search ("Søg adresse, CHR eller CVR", also Navn and Ejer),
 * "Alle postnumre (n)", "Viser x af y" and per property Ejendom, Postnr. og by, Områder, CHR-nr., CVR-nr., Ejer and
 * Redigér. The list is filtered and sorted A–Å by the server; an answer for filters that changed meanwhile is dropped.
 * The Ejendom header turns the order around (EM-1). The whole row opens the card. No import, no Kilde (E5) and no
 * delete (X7).
 */
@Component({
  selector: 'app-compliance-properties-page',
  imports: [FormsModule, MatCard, MatIcon, MatIconButton, MatTooltip, TranslatePipe, CompliancePageTitleComponent],
  templateUrl: './properties-page.component.html',
})
export class CompliancePropertiesPageComponent implements OnInit, OnDestroy {
  private service = inject(CompliancePropertiesService);
  private dialog = inject(MatDialog);
  private router = inject(Router);

  readonly zipCity = zipCityText;
  readonly addressUnder = addressUnderName;

  search = '';
  zip: string | null = null;

  /** As the server sends them: A–Å by name. */
  rows: PropertyOverviewRow[] = [];
  /** `rows` in the order the Ejendom header asks for. */
  shownRows: PropertyOverviewRow[] = [];
  descending = false;
  zipCodes: PropertyZipCodeModel[] = [];
  total = 0;
  loaded = false;
  error: string | null = null;

  /** The search the last list call was sent with: the debounced search reloads only when it differs. */
  private loadedSearch = '';
  private reloads = new Subject<void>();
  private searchChanges = new Subject<string>();
  private subscriptions = new Subscription();

  ngOnInit(): void {
    this.subscriptions.add(this.reloads.pipe(
      switchMap(() => {
        this.loadedSearch = this.search.trim();
        return this.service.list({search: this.search, zip: this.zip}).pipe(requireSuccess(), catchError(e => {
          this.error = complianceErrorText(e, PROPERTIES_LOAD_ERROR);
          return of(null);
        }));
      }),
    ).subscribe(result => {
      if (!result) {
        return;
      }
      this.error = null;
      this.rows = result.model?.items ?? [];
      this.order();
      this.zipCodes = result.model?.zipCodes ?? [];
      this.total = result.model?.total ?? 0;
      this.loaded = true;
    }));
    this.subscriptions.add(this.searchChanges.pipe(debounceTime(PROPERTIES_SEARCH_DEBOUNCE_MS))
      .subscribe(search => {
        if (search !== this.loadedSearch) {
          this.reloads.next();
        }
      }));
    this.reloads.next();
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  onSearchChange(value: string): void {
    this.search = value;
    this.searchChanges.next(value.trim());
  }

  onZipChange(zip: string | null): void {
    this.zip = zip;
    this.reloads.next();
  }

  /** The Ejendom header: A–Å, then Å–A. */
  toggleSort(): void {
    this.descending = !this.descending;
    this.order();
  }

  private order(): void {
    this.shownRows = this.descending ? [...this.rows].reverse() : this.rows;
  }

  /** "‹postnr.› ‹by› (n)" in the postcode select. */
  zipLabel(zip: PropertyZipCodeModel): string {
    return [zip.zip, zip.city].filter(x => !!x).join(' ') + ` (${zip.count})`;
  }

  /** The property card (R6). */
  openCard(row: PropertyOverviewRow): void {
    this.router.navigate([COMPLIANCE_MODULE_URL, 'properties', row.id]);
  }

  /** "+ Tilføj områder": the matrix (R5); Ejendomme › Opsætning is in the menu. */
  openSetup(): void {
    this.router.navigate([PROPERTY_SETUP_URL]);
  }

  openCreate(): void {
    this.openDialog(null);
  }

  edit(row: PropertyOverviewRow): void {
    this.openDialog(row);
  }

  private openDialog(row: PropertyOverviewRow | null): void {
    const data: PropertyDialogData = {row};
    this.dialog.open<CompliancePropertyDialogComponent, PropertyDialogData, PropertyDialogResult>(
      CompliancePropertyDialogComponent, {data, minWidth: 640, maxWidth: '95vw'})
      .afterClosed().subscribe(result => {
        if (result) {
          this.reloads.next();
        }
      });
  }
}
