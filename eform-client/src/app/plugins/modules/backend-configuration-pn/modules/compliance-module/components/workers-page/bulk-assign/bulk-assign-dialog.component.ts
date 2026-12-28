import {Component, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Observable, finalize} from 'rxjs';
import {CommonDictionaryModel, OperationDataResult} from 'src/app/common/models';
import {
  WorkerBulkKind,
  WorkerBulkMode,
  WorkerBulkResultModel,
  WorkerBulkWorkerResultModel,
  WorkerCoverageModel,
  WorkerListRow,
  WorkerTakeoverChoice,
  WorkerRefModel,
  WorkerTakeoverModel,
  applyRefusal,
  namesPreview,
  workerFullName,
} from '../../../models/compliance-workers.models';
import {complianceErrorText, requireSuccess} from '../../../services/compliance-errors';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerTakeoverComponent} from '../takeover/takeover.component';
import {WorkerLanguageOption} from '../../../models/compliance-workers.models';

export interface WorkerBulkDialogData {
  kind: WorkerBulkKind;
  rows: WorkerListRow[];
  properties: WorkerRefModel[];
  tags: CommonDictionaryModel[];
  languages: WorkerLanguageOption[];
}

/** What the page shows once the call has answered: the success text and the workers that could not be changed. */
export interface WorkerBulkDialogResult {
  message: string | null;
  failures: WorkerBulkWorkerResultModel[];
}

/** The success sentence of each kind and mode (properties never offers remove). */
const SUCCESS_KEYS: Record<'properties' | 'groups', Partial<Record<WorkerBulkMode, string>>> = {
  properties: {
    add: 'Compliance bulk: {{count}} workers have been given access to {{names}}.',
    replace: 'Compliance bulk: {{count}} workers now only have access to {{names}}.',
  },
  groups: {
    add: 'Compliance bulk: {{count}} workers are now also in {{names}}.',
    replace: 'Compliance bulk: {{count}} workers are now only in {{names}}.',
    remove: 'Compliance bulk: {{count}} workers have been taken out of {{names}}.',
  },
};

/** The radios of each kind, as Skallen draws them: the mode, its label and its explanation. */
export const BULK_MODES: Record<'properties' | 'groups', {mode: WorkerBulkMode; label: string; hint: string}[]> = {
  properties: [
    {mode: 'add', label: 'Compliance bulk: Add access', hint: 'Compliance bulk: they keep the properties they already have'},
    {mode: 'replace', label: 'Compliance bulk: Replace access', hint: 'Compliance bulk: they only get access to the chosen ones'},
  ],
  groups: [
    {mode: 'add', label: 'Compliance bulk: Add', hint: 'Compliance bulk: they keep the groups they are already in'},
    {mode: 'replace', label: 'Compliance bulk: Replace', hint: 'Compliance bulk: they are only in the chosen groups'},
    {mode: 'remove', label: 'Compliance bulk: Remove', hint: 'Compliance bulk: they are taken out of the chosen groups'},
  ],
};

/**
 * R13 "Tildel ejendom / gruppe / sprog til ‹n› medarbejdere" (spec 2026-12-26-compliance-bulk-assign-r13-design.md):
 * one dialog for the three bulk calls. A change that would leave a group without coverage answers with the gaps, and
 * the dialog then shows R10's "Vælg, hvem der overtager" in place of its form and posts again with the takeovers.
 */
@Component({
  selector: 'app-compliance-worker-bulk-assign-dialog',
  imports: [
    FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe, ComplianceWorkerTakeoverComponent,
  ],
  templateUrl: './bulk-assign-dialog.component.html',
})
export class ComplianceWorkerBulkAssignDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceWorkerBulkAssignDialogComponent, WorkerBulkDialogResult>>(MatDialogRef);
  private service = inject(ComplianceWorkersService);
  private translate = inject(TranslateService);
  readonly data = inject<WorkerBulkDialogData>(MAT_DIALOG_DATA);

  readonly names = namesPreview(this.data.rows.map(workerFullName));
  /** The takeover step's "‹navn›" (Skallen): the worker's name, or "‹n› medarbejdere". */
  readonly leavingName = this.data.rows.length === 1
    ? workerFullName(this.data.rows[0])
    : this.translate.instant('Compliance bulk: {{count}} workers', {count: this.data.rows.length});
  readonly modes = this.data.kind === 'language' ? [] : BULK_MODES[this.data.kind];

  mode: WorkerBulkMode = 'add';
  chosen = new Set<number>();
  languageCode = this.data.languages[0]?.languageCode ?? 'da';
  search = '';
  saving = false;
  error: string | null = null;
  /** R10: the gaps the server answered with; the takeover step is shown while set. */
  coverage: WorkerCoverageModel | null = null;
  /** R10: the choices of the takeover step, kept across "Tilbage" and a second coverage refusal. */
  kept: WorkerTakeoverModel[] = [];

  /** The properties or groups to choose from; properties are filtered by the search. */
  get options(): WorkerRefModel[] {
    if (this.data.kind === 'groups') {
      return this.data.tags;
    }
    const search = this.search.trim().toLocaleLowerCase();
    return this.data.properties.filter(p => !search || p.name.toLocaleLowerCase().includes(search));
  }

  toggle(id: number): void {
    if (!this.chosen.delete(id)) {
      this.chosen.add(id);
    }
    this.error = null;
  }

  save(): void {
    if (this.data.kind !== 'language' && this.chosen.size === 0) {
      this.error = this.data.kind === 'properties'
        ? 'Compliance bulk: Choose at least one property.'
        : 'Compliance bulk: Choose at least one group.';
      return;
    }
    this.send({takeovers: [], skipMiljoeteam: false});
  }

  /** R10: "Overtag og gem" / "Gem uden at tildele". */
  takeOver(choice: WorkerTakeoverChoice): void {
    this.kept = choice.takeovers;
    this.send(choice);
  }

  /** R10: "Tilbage" from the takeover step. */
  backToForm(kept: WorkerTakeoverModel[]): void {
    this.kept = kept;
    this.coverage = null;
  }

  cancel(): void {
    this.dialogRef.close();
  }

  private send(choice: WorkerTakeoverChoice): void {
    this.saving = true;
    this.error = null;
    this.call(choice)
      .pipe(requireSuccess(), finalize(() => (this.saving = false)))
      .subscribe({
        next: result => this.close(result.model?.results ?? []),
        error: e => applyRefusal(this, e, complianceErrorText),
      });
  }

  private call(choice: WorkerTakeoverChoice): Observable<OperationDataResult<WorkerBulkResultModel>> {
    const siteIds = this.data.rows.map(r => r.siteId);
    const ids = [...this.chosen];
    const takeover = choice.takeovers.length || choice.skipMiljoeteam ? choice : {};
    switch (this.data.kind) {
      case 'properties':
        return this.service.bulkProperties({
          siteIds, propertyIds: ids, mode: this.mode === 'replace' ? 'replace' : 'add', ...takeover,
        });
      case 'groups':
        return this.service.bulkGroups({siteIds, tagIds: ids, mode: this.mode, ...takeover});
      default:
        return this.service.bulkLanguage({siteIds, languageCode: this.languageCode});
    }
  }

  private close(results: WorkerBulkWorkerResultModel[]): void {
    const done = results.filter(r => r.success).length;
    this.dialogRef.close({
      message: done ? this.successText(done) : null,
      failures: results.filter(r => !r.success),
    });
  }

  /** Skallen's sentence for what happened: names up to three, else a count. */
  private successText(count: number): string {
    const t = (key: string, params: Record<string, unknown>) => this.translate.instant(key, params);
    if (this.data.kind === 'language') {
      const name = this.data.languages.find(l => l.languageCode === this.languageCode)?.name ?? this.languageCode;
      return t('Compliance bulk: {{count}} workers now have the language {{name}} ({{code}}).',
        {count, name: this.translate.instant(name), code: this.languageCode});
    }
    const source = this.data.kind === 'properties' ? this.data.properties : this.data.tags;
    const chosen = source.filter(x => this.chosen.has(x.id)).map(x => x.name);
    const names = this.data.kind === 'properties' && chosen.length > 3
      ? t('Compliance bulk: {{count}} properties', {count: chosen.length})
      : chosen.join(', ');
    return t(SUCCESS_KEYS[this.data.kind][this.mode]!, {count, names});
  }
}
