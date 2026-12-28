import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {RouterLink} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, Subject, Subscription, catchError, debounceTime, finalize, map, of, switchMap} from 'rxjs';
import {
  AREA_MATRIX_PAGE_SIZE,
  AreaMatrixApplyResult,
  AreaMatrixRowModel,
  AreaMatrixTypeModel,
  groupMatrixColumns,
  matrixCount,
} from '../../models/compliance-area-matrix.models';
import {
  AreaMatrixDraft,
  areaMatrixDraftStorageKey,
  copyDraftRow,
  draftByProperty,
  draftCellKey,
  draftChanges,
  draftTotals,
  parseDraft,
  setDraftCell,
  setDraftColumn,
  toggleDraftCell,
} from '../../models/compliance-area-matrix-draft';
import {PropertyLocationKind} from '../../models/compliance-locations.models';
import {clearBrowserDraft, readBrowserDraft, writeBrowserDraft} from '../../services/browser-draft.storage';
import {ComplianceAreaMatrixService} from '../../services/compliance-area-matrix.service';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {
  ApproveTransferData,
  ApproveTransferOutcome,
  ComplianceApproveTransferDialogComponent,
} from '../approve-transfer-dialog/approve-transfer-dialog.component';
import {AreaMatrixCellEvent, ComplianceAreaMatrixComponent} from '../area-matrix/area-matrix.component';
import {
  AreaMatrixCellChoice,
  AreaMatrixCellDialogData,
  ComplianceAreaMatrixCellDialogComponent,
} from '../area-matrix-cell-dialog/area-matrix-cell-dialog.component';
import {ComplianceDraftBarComponent} from '../draft-bar/draft-bar.component';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';

/** Shown when the matrix did not arrive (a refusal without a reason, or no answer at all). */
export const AREA_MATRIX_LOAD_ERROR = 'Compliance area matrix: The matrix could not be loaded';

/** How long the search waits for typing to pause before it reloads. */
export const AREA_MATRIX_SEARCH_DEBOUNCE_MS = 300;

/** "Områder", opened on its Typer tab: where the type names come from. */
export const AREA_TYPES_LINK = `${COMPLIANCE_MODULE_URL}/areas`;

/** The category chips, in Skallen's order. */
export const AREA_MATRIX_CHIPS: readonly {kind: PropertyLocationKind; label: string}[] = [
  {kind: PropertyLocationKind.Stable, label: 'Compliance area matrix: Stables'},
  {kind: PropertyLocationKind.Room, label: 'Compliance area matrix: Rooms'},
  {kind: PropertyLocationKind.Outdoor, label: 'Compliance area matrix: Outdoor'},
];

/**
 * "Ejendomme › Opsætning" of Compliance (ny): every live property × the customer's open area types, with search and
 * pages of 200 (R5). N3 makes the cells a draft kept in the tab (E7), with category chips, column and row bulk
 * actions, a cell dialog for cells of 2 or more (E3) and "Godkend og overfør". Route compliance-module/properties/setup.
 */
@Component({
  selector: 'app-compliance-area-matrix-page',
  imports: [FormsModule, MatCard, RouterLink, TranslatePipe, CompliancePageTitleComponent,
    ComplianceAreaMatrixComponent, ComplianceDraftBarComponent],
  providers: [ComplianceAreaMatrixService],
  templateUrl: './area-matrix-page.component.html',
})
export class ComplianceAreaMatrixPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceAreaMatrixService);
  private dialog = inject(MatDialog);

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

  /** The cells changed since the matrix was read (N3), on every page. */
  draft: AreaMatrixDraft = {};
  /** "+n · −m på k ejendomme", kept with the draft. */
  totals = draftTotals({});
  /** The sessionStorage key of the draft; null until the matrix says whose it is, or when it cannot be kept. */
  private draftStorageKey: string | null = null;
  /** The kinds whose columns are hidden by the chips. */
  hiddenKinds = new Set<PropertyLocationKind>();
  /** "n celler med 2 eller flere områder er ikke ændret" after a bulk action; 0 hides it. */
  skippedCells = 0;
  applying = false;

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
      this.restoreDraft(result.model.draftScope);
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

  /** The chips of the kinds that have a type. */
  get chips(): typeof AREA_MATRIX_CHIPS {
    const kinds = new Set(this.types.map(t => t.kind));
    return AREA_MATRIX_CHIPS.filter(chip => kinds.has(chip.kind));
  }

  /** The columns the chips show. */
  get shownTypes(): AreaMatrixTypeModel[] {
    return this.types.filter(t => !this.hiddenKinds.has(t.kind));
  }

  /** A chip shows or hides its group; the last shown one stays. */
  toggleKind(kind: PropertyLocationKind): void {
    const next = new Set(this.hiddenKinds);
    if (next.has(kind)) {
      next.delete(kind);
    } else if (this.chips.filter(chip => !next.has(chip.kind)).length > 1) {
      next.add(kind);
    }
    this.hiddenKinds = next;
  }

  onCellToggle({row, type}: AreaMatrixCellEvent): void {
    const next = toggleDraftCell(this.draft, row, type);
    if (next) {
      this.setDraft(next);
    } else {
      this.openCell({row, type});
    }
  }

  onColumnToggle(type: AreaMatrixTypeModel): void {
    const result = setDraftColumn(this.draft, this.rows, type);
    this.skippedCells = result.skipped;
    this.setDraft(result.draft);
  }

  onRowCopy(row: AreaMatrixRowModel): void {
    const result = copyDraftRow(this.draft, this.rows, row, groupMatrixColumns(this.shownTypes).flatMap(g => g.types));
    this.skippedCells = result.skipped;
    this.setDraft(result.draft);
  }

  openCell({row, type}: AreaMatrixCellEvent): void {
    const entry = this.draft[draftCellKey(row.propertyId, type.id)];
    const current = matrixCount(row, type.id);
    const data: AreaMatrixCellDialogData = {
      service: this.service, propertyId: row.propertyId, typeId: type.id, propertyName: row.name,
      typeName: type.name, currentCount: current, targetCount: entry?.targetCount ?? current,
      closeLocationIds: entry?.closeLocationIds ?? [],
    };
    this.dialog.open<ComplianceAreaMatrixCellDialogComponent, AreaMatrixCellDialogData, AreaMatrixCellChoice>(
      ComplianceAreaMatrixCellDialogComponent, {data, autoFocus: false})
      .afterClosed().subscribe(choice => {
        if (choice) {
          this.setDraft(setDraftCell(this.draft, row, type, choice.targetCount, choice.closeLocationIds));
        }
      });
  }

  undoDraft(): void {
    this.skippedCells = 0;
    this.setDraft({});
  }

  /** "Godkend og overfør": the shared dialog shows the diff, sends it once and shows the result. */
  approve(): void {
    const groups = draftByProperty(this.draft).map(group => ({
      title: group.propertyName,
      items: group.cells.map(cell => ({
        label: cell.typeName,
        change: cell.targetCount > cell.expectedCount ? 'add' as const : 'remove' as const,
        count: Math.abs(cell.targetCount - cell.expectedCount),
      })),
    }));
    const data: ApproveTransferData = {
      title: 'Compliance area matrix: Approve and transfer to the properties',
      lead: 'Compliance area matrix: The following is transferred to the properties. Closed areas leave the pickers, but data and history are kept.',
      groups,
      apply: () => this.applyDraft(),
    };
    this.dialog.open<ComplianceApproveTransferDialogComponent, ApproveTransferData, boolean>(
      ComplianceApproveTransferDialogComponent, {data, autoFocus: false})
      .afterClosed().subscribe(applied => {
        if (applied) {
          this.reloads.next();
        }
      });
  }

  /** Sends the draft; once the server answered the draft is cleared (a refused cell is re-done from fresh counts). */
  private applyDraft(): Observable<ApproveTransferOutcome> {
    const draft = this.draft;
    this.applying = true;
    return this.service.apply(draftChanges(draft)).pipe(
      requireSuccess(),
      map(result => {
        this.skippedCells = 0;
        this.setDraft({});
        return this.outcome(draft, result.model);
      }),
      finalize(() => (this.applying = false)),
    );
  }

  private outcome(draft: AreaMatrixDraft, result: AreaMatrixApplyResult): ApproveTransferOutcome {
    const names = (propertyId: number, typeId: number) => {
      const cell = draft[draftCellKey(propertyId, typeId)];
      return {property: cell?.propertyName ?? `${propertyId}`, type: cell?.typeName ?? `${typeId}`};
    };
    return {
      summary: {
        key: 'Compliance area matrix: Transferred to the properties: {{added}} added, {{closed}} closed.',
        params: {added: result.added, closed: result.closed},
      },
      refused: result.refused.map(refusal => {
        const {property, type} = names(refusal.propertyId, refusal.typeId);
        return {
          title: property, label: type,
          message: refusal.detail ? `${refusal.message} (${refusal.detail})` : refusal.message,
        };
      }),
      notes: result.applied.filter(cell => cell.note).map(cell => {
        const {property, type} = names(cell.propertyId, cell.typeId);
        return `${type} · ${property}: ${cell.note}`;
      }),
    };
  }

  private setDraft(draft: AreaMatrixDraft): void {
    this.assignDraft(draft);
    if (!this.draftStorageKey) {
      return;
    }
    if (Object.keys(draft).length) {
      writeBrowserDraft(this.draftStorageKey, draft);
    } else {
      clearBrowserDraft(this.draftStorageKey);
    }
  }

  /** The tab's stored draft of this user on this tenant, read once per scope. */
  private restoreDraft(scope: string | undefined): void {
    const key = scope ? areaMatrixDraftStorageKey(scope) : null;
    if (key === this.draftStorageKey) {
      return;
    }
    this.draftStorageKey = key;
    const stored = key ? readBrowserDraft(key) : null;
    this.assignDraft(parseDraft(stored));
    if (key && stored != null && !Object.keys(this.draft).length) {
      // A stored draft that does not parse is dropped.
      clearBrowserDraft(key);
    }
  }

  private assignDraft(draft: AreaMatrixDraft): void {
    this.draft = draft;
    this.totals = draftTotals(draft);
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
