import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, Subject, Subscription, catchError, finalize, map, of, switchMap} from 'rxjs';
import {CommonDictionaryModel} from 'src/app/common/models';
import {
  WORKER_FUNCTION_COLUMNS,
  WorkerFunctionChange,
  WorkerFunctionColumn,
  WorkerFunctionsApplyResult,
  WorkerFunctionsRow,
  WritableWorkerFunction,
  followsRoleStandard,
  matchesWorkerSearch,
  workerFunctionsDraftStorageKey,
  workerSetupInitials,
} from '../../models/compliance-worker-functions.models';
import {
  WorkerFunctionsDraft,
  copyWorkerDraftRow,
  isWorkerCellLocked,
  parseWorkerDraft,
  pruneWorkerDraft,
  setWorkerDraftColumn,
  toggleWorkerDraftCell,
  workerDraftChanges,
  workerDraftTotals,
  workerDraftKey,
  workerDraftValue,
} from '../../models/compliance-worker-functions-draft';
import {WorkerRoleModel, workerFullName} from '../../models/compliance-workers.models';
import {clearBrowserDraft, readBrowserDraft, writeBrowserDraft} from '../../services/browser-draft.storage';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceWorkerFunctionsService} from '../../services/compliance-worker-functions.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {
  ApproveTransferData,
  ApproveTransferOutcome,
  ComplianceApproveTransferDialogComponent,
} from '../approve-transfer-dialog/approve-transfer-dialog.component';
import {ComplianceDraftBarComponent} from '../draft-bar/draft-bar.component';
import {ComplianceRoleRightsToggleComponent} from '../role-rights-toggle/role-rights-toggle.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';

/** Shown when the matrix did not arrive (a refusal without a reason, or no answer at all). */
export const WORKER_FUNCTIONS_LOAD_ERROR = 'Compliance worker functions: The functions could not be loaded';

/** The functions' names in the approve dialog ("+ Adhoc · − Kemi"). */
const FUNCTION_LABELS: Record<WritableWorkerFunction, string> = {adhoc: 'Adhoc', archive: 'Arkiv', chemical: 'Kemi'};

/**
 * "Medarbejdere › Opsætning" of Compliance (ny) (R12): every active worker × the functions (M5). Adhoc, Arkiv and Kemi
 * are a draft kept in the tab (N3's storage, bar and "Godkend og overfør"); Timeregistrering, Halebid and Compliance are
 * read only; eBoard, Beskeder and Udstyr are not in this version. Route compliance-module/workers/setup.
 */
@Component({
  selector: 'app-compliance-worker-functions-page',
  imports: [FormsModule, MatCard, MatIcon, MatTooltip, TranslatePipe, CompliancePageTitleComponent,
    ComplianceDraftBarComponent, ComplianceRoleRightsToggleComponent],
  providers: [ComplianceWorkerFunctionsService],
  templateUrl: './worker-functions-page.component.html',
})
export class ComplianceWorkerFunctionsPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceWorkerFunctionsService);
  private workersService = inject(ComplianceWorkersService);
  private groupsService = inject(ComplianceWorkerGroupsService);
  private dialog = inject(MatDialog);

  readonly columns = WORKER_FUNCTION_COLUMNS;
  readonly fullName = workerFullName;
  readonly initials = workerSetupInitials;
  /** Blue = gets access, red = loses it (Skallen, N3). */
  readonly changeBackground = {
    add: 'color-mix(in srgb, var(--mat-sys-primary, #1565c0) 14%, transparent)',
    remove: 'color-mix(in srgb, var(--mat-sys-error, #c62828) 12%, transparent)',
  };

  rows: WorkerFunctionsRow[] = [];
  roles: WorkerRoleModel[] = [];
  groups: CommonDictionaryModel[] = [];
  search = '';
  roleId: number | null = null;
  tagId: number | null = null;
  loaded = false;
  error: string | null = null;
  /** The Rolle-rettigheder switch (R17a); null until the server said (no toggle then). */
  roleRightsEnabled: boolean | null = null;

  draft: WorkerFunctionsDraft = {};
  totals = workerDraftTotals({});
  /** "n celler er låst og ikke ændret" after a bulk action; 0 hides it. */
  skippedCells = 0;
  applying = false;
  private draftStorageKey: string | null = null;

  private reloads = new Subject<void>();
  private subscriptions = new Subscription();

  ngOnInit(): void {
    this.subscriptions.add(this.reloads.pipe(
      switchMap(() => this.service.get().pipe(
        requireSuccess(),
        map(result => result.model),
        catchError(e => {
          this.error = complianceErrorText(e, WORKER_FUNCTIONS_LOAD_ERROR);
          return of(null);
        }),
      )),
    ).subscribe(model => {
      if (!model) {
        return;
      }
      this.error = null;
      this.rows = model.rows;
      this.roleRightsEnabled = model.roleRightsEnabled ?? null;
      this.restoreDraft(model.draftScope);
      this.loaded = true;
    }));
    this.reloads.next();
    this.subscriptions.add(this.workersService.roles().pipe(requireSuccess(), catchError(() => of(null)))
      .subscribe(result => this.roles = [...(result?.model ?? [])].sort((a, b) => a.sortOrder - b.sortOrder)));
    this.subscriptions.add(this.groupsService.list().pipe(requireSuccess(), catchError(() => of(null)))
      .subscribe(result => this.groups = (result?.model?.groups ?? [])
        .map(g => ({id: g.tagId, name: g.name}) as CommonDictionaryModel)));
  }

  /** Reads the matrix again (after the Rolle-rettigheder switch changed). */
  reload(): void {
    this.reloads.next();
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  /** The rows the search and the Rolle and Gruppe filters show; the bulk actions act on them. */
  get shownRows(): WorkerFunctionsRow[] {
    return this.rows.filter(row => matchesWorkerSearch(row, this.search)
      && (this.roleId == null || row.roleId === this.roleId)
      && (this.tagId == null || row.tagIds.includes(this.tagId)));
  }

  /** The cell's value: the draft's for a writable column, the worker's for a read-only one. */
  value(row: WorkerFunctionsRow, column: WorkerFunctionColumn): boolean {
    return column.fn ? workerDraftValue(this.draft, row, column.fn) : column.value!(row);
  }

  /** Blue = gets access, red = loses it (Skallen, N3); empty when unchanged. */
  change(row: WorkerFunctionsRow, column: WorkerFunctionColumn): 'add' | 'remove' | null {
    const fn = column.fn;
    if (!fn) {
      return null;
    }
    const value = workerDraftValue(this.draft, row, fn);
    if (value === row[fn]) {
      return null;
    }
    return value ? 'add' : 'remove';
  }

  /** R17b: "· standard" after the tick while the cell (or its draft) follows the role's standard. */
  followsStandard(row: WorkerFunctionsRow, column: WorkerFunctionColumn): boolean {
    return !!column.fn && followsRoleStandard(row, column.fn, workerDraftValue(this.draft, row, column.fn));
  }

  lock(row: WorkerFunctionsRow, column: WorkerFunctionColumn): string | null {
    return column.fn ? row.locks?.[column.fn] ?? null : null;
  }

  isLocked(row: WorkerFunctionsRow, column: WorkerFunctionColumn): boolean {
    return !column.fn || isWorkerCellLocked(row, column.fn);
  }

  onCellToggle(row: WorkerFunctionsRow, column: WorkerFunctionColumn): void {
    if (column.fn && !isWorkerCellLocked(row, column.fn)) {
      this.setDraft(toggleWorkerDraftCell(this.draft, row, column.fn));
    }
  }

  onColumnToggle(column: WorkerFunctionColumn): void {
    if (!column.fn) {
      return;
    }
    const result = setWorkerDraftColumn(this.draft, this.shownRows, column.fn);
    this.skippedCells = result.skipped;
    this.setDraft(result.draft);
  }

  onRowCopy(row: WorkerFunctionsRow): void {
    const result = copyWorkerDraftRow(this.draft, this.shownRows, row);
    this.skippedCells = result.skipped;
    this.setDraft(result.draft);
  }

  undoDraft(): void {
    this.skippedCells = 0;
    this.setDraft({});
  }

  /** "Godkend og overfør": the shared dialog shows the diff per worker, sends it once and shows the result. */
  approve(): void {
    const names = this.names();
    const bySite = new Map<number, ApproveTransferData['groups'][number]>();
    for (const change of workerDraftChanges(this.draft)) {
      const group = bySite.get(change.siteId) ?? {title: names.get(change.siteId) ?? `${change.siteId}`, items: []};
      group.items.push({label: FUNCTION_LABELS[change.fn], change: change.value ? 'add' : 'remove', count: 1});
      bySite.set(change.siteId, group);
    }
    const data: ApproveTransferData = {
      title: 'Compliance worker functions: Approve and transfer to the workers',
      lead: 'Compliance worker functions: The following is transferred to the workers (the Functions column in Workers).',
      groups: [...bySite.values()].sort((a, b) => a.title.localeCompare(b.title, 'da')),
      apply: () => this.applyDraft(names),
    };
    this.dialog.open<ComplianceApproveTransferDialogComponent, ApproveTransferData, boolean>(
      ComplianceApproveTransferDialogComponent, {data, autoFocus: false})
      .afterClosed().subscribe(applied => {
        if (applied) {
          this.reloads.next();
        }
      });
  }

  /** Sends the draft; once the server answered the draft is cleared (a refused cell is re-done from the fresh read). */
  private applyDraft(names: Map<number, string>): Observable<ApproveTransferOutcome> {
    const changes = workerDraftChanges(this.draft);
    this.applying = true;
    return this.service.apply(changes).pipe(
      requireSuccess(),
      map(result => {
        this.skippedCells = 0;
        this.setDraft({});
        return this.outcome(result.model, names, changes);
      }),
      finalize(() => (this.applying = false)),
    );
  }

  /** "Overført: n ændringer på k medarbejdere": k counts the workers with a change that was not refused. */
  private outcome(result: WorkerFunctionsApplyResult, names: Map<number, string>,
    changes: WorkerFunctionChange[]): ApproveTransferOutcome {
    const refused = new Set(result.refused.map(x => workerDraftKey(x.siteId, x.fn)));
    const workers = new Set(changes.filter(x => !refused.has(workerDraftKey(x.siteId, x.fn))).map(x => x.siteId));
    return {
      summary: {
        key: 'Compliance worker functions: Transferred: {{applied}} changes on {{workers}} workers.',
        params: {applied: result.applied, workers: workers.size},
      },
      refused: result.refused.map(refusal => ({
        title: names.get(refusal.siteId) ?? `${refusal.siteId}`,
        label: FUNCTION_LABELS[refusal.fn] ?? refusal.fn,
        message: refusal.message,
      })),
      notes: [],
    };
  }

  private names(): Map<number, string> {
    return new Map(this.rows.map(row => [row.siteId, workerFullName(row)]));
  }

  private setDraft(draft: WorkerFunctionsDraft): void {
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

  /**
   * The tab's stored draft of this user on this tenant, read on the first load of a scope. On every read the draft is
   * pruned against the fresh rows (a worker gone, a cell now locked or already at its value).
   */
  private restoreDraft(scope: string | undefined): void {
    const key = scope ? workerFunctionsDraftStorageKey(scope) : null;
    if (key !== this.draftStorageKey) {
      this.draftStorageKey = key;
      const stored = key ? readBrowserDraft(key) : null;
      this.assignDraft(parseWorkerDraft(stored));
    }
    this.setDraft(pruneWorkerDraft(this.draft, this.rows));
  }

  private assignDraft(draft: WorkerFunctionsDraft): void {
    this.draft = draft;
    this.totals = workerDraftTotals(draft);
  }
}
