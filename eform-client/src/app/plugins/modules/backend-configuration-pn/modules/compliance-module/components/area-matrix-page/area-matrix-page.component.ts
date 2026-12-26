import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCard} from '@angular/material/card';
import {RouterLink} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Subject, Subscription, catchError, debounceTime, map, of, switchMap} from 'rxjs';
import {
  AREA_MATRIX_PAGE_SIZE,
  AreaMatrixRowModel,
  AreaMatrixTypeModel,
} from '../../models/compliance-area-matrix.models';
import {ComplianceAreaMatrixService} from '../../services/compliance-area-matrix.service';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceAreaMatrixComponent} from '../area-matrix/area-matrix.component';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';

/** Shown when the matrix did not arrive (a refusal without a reason, or no answer at all). */
export const AREA_MATRIX_LOAD_ERROR = 'Compliance area matrix: The matrix could not be loaded';

/** How long the search waits for typing to pause before it reloads. */
export const AREA_MATRIX_SEARCH_DEBOUNCE_MS = 300;

/** "Områder", opened on its Typer tab: where the type names come from. */
export const AREA_TYPES_LINK = `${COMPLIANCE_MODULE_URL}/areas`;

/**
 * "Ejendomme › Opsætning" of Compliance (ny) (R5, read only): every live property × the customer's open area types,
 * with search and pages of 200. Route compliance-module/properties/setup.
 */
@Component({
  selector: 'app-compliance-area-matrix-page',
  imports: [FormsModule, MatCard, RouterLink, TranslatePipe, ComplianceModuleTabsComponent,
    ComplianceAreaMatrixComponent],
  providers: [ComplianceAreaMatrixService],
  templateUrl: './area-matrix-page.component.html',
})
export class ComplianceAreaMatrixPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceAreaMatrixService);

  readonly areaTypesLink = AREA_TYPES_LINK;
  readonly pageSize = AREA_MATRIX_PAGE_SIZE;

  types: AreaMatrixTypeModel[] = [];
  rows: AreaMatrixRowModel[] = [];
  total = 0;
  page = 0;
  search = '';
  loaded = false;
  error: string | null = null;
  /** The search the shown page was loaded with: the empty text and the debounced reload depend on it. */
  loadedSearch = '';
  /** The page the shown rows are: a failed load goes back to it. */
  private loadedPage = 0;

  private reloads = new Subject<void>();
  private searchChanges = new Subject<string>();
  private subscriptions = new Subscription();

  ngOnInit(): void {
    this.subscriptions.add(this.reloads.pipe(
      switchMap(() => {
        const search = this.search.trim();
        return this.service.get({search, page: this.page, pageSize: this.pageSize}).pipe(
          requireSuccess(),
          map(result => ({search, model: result.model})),
          catchError(e => {
            this.error = complianceErrorText(e, AREA_MATRIX_LOAD_ERROR);
            // The rows shown are still the last page that arrived.
            this.page = this.loadedPage;
            return of(null);
          }),
        );
      }),
    ).subscribe(result => {
      if (!result) {
        return;
      }
      this.error = null;
      ({types: this.types, rows: this.rows, total: this.total} = result.model);
      this.loadedSearch = result.search;
      this.loadedPage = this.page;
      this.loaded = true;
    }));
    this.subscriptions.add(this.searchChanges.pipe(debounceTime(AREA_MATRIX_SEARCH_DEBOUNCE_MS))
      .subscribe(search => {
        if (search !== this.loadedSearch) {
          this.page = 0;
          this.reloads.next();
        }
      }));
    this.reloads.next();
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  get pageCount(): number {
    return Math.max(1, Math.ceil(this.total / this.pageSize));
  }

  /** "Viser x–y af n". */
  get firstShown(): number {
    return this.rows.length ? this.page * this.pageSize + 1 : 0;
  }

  get lastShown(): number {
    return this.page * this.pageSize + this.rows.length;
  }

  onSearchChange(value: string): void {
    this.search = value;
    this.searchChanges.next(value.trim());
  }

  goToPage(page: number): void {
    if (page < 0 || page >= this.pageCount || page === this.page) {
      return;
    }
    this.page = page;
    this.reloads.next();
  }
}
