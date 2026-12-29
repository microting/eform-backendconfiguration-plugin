import {Component, Injector, inject} from '@angular/core';
import {MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {saveAs} from 'file-saver';
import {catchError, defaultIfEmpty, finalize, map, of} from 'rxjs';
import {BackendConfigurationPnPropertiesService} from '../../../../../services/backend-configuration-pn-properties.service';
import {
  WorkerImportPreviewModel,
  WorkerImportResultModel,
  WorkerImportRowModel,
  WorkerImportRowResultModel,
  WorkerImportStatus,
  dayText,
  importCounts,
  importUnknownGroups,
  referencePeriodText,
} from '../../../models/compliance-workers.models';
import {complianceErrorText, requireSuccess} from '../../../services/compliance-errors';
import {ComplianceWorkerGroupsService} from '../../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';

export type WorkerImportStep = 'file' | 'check' | 'done';

/** What the page needs after "Luk": the workers that were created, to mark them "Importeret". */
export interface WorkerImportDialogResult {
  importedSiteIds: number[];
}

/** The twelve columns of the file (spec "The file"): header, required, valid values, and what an empty cell gives. */
export const IMPORT_COLUMNS: {header: string; required: boolean; values: string; empty: string}[] = [
  {header: 'Fornavn', required: true, values: 'Compliance import: Text', empty: 'Compliance import: Error'},
  {header: 'Efternavn', required: true, values: 'Compliance import: Text', empty: 'Compliance import: Error'},
  {header: 'Mobilnummer', required: true, values: 'Compliance import: Danish 8 digits, or + and country code',
    empty: 'Compliance import: Error'},
  {header: 'E-mail', required: false, values: 'name@example.com', empty: 'Compliance import: No e-mail'},
  {header: 'Lønnummer', required: false, values: 'Compliance import: Unique among active workers',
    empty: 'Compliance import: No employee number'},
  {header: 'Ansættelsesdato', required: true, values: 'Compliance import: dd-mm-yyyy, or a date cell',
    empty: 'Compliance import: Error'},
  {header: 'Rolle', required: false, values: 'Compliance import: A role name or key', empty: 'Medarbejder'},
  {header: 'Medarbejdergruppe', required: false, values: 'Compliance import: Groups, ; between them',
    empty: 'Compliance import: Warning'},
  {header: 'Sprog', required: false, values: 'da, en, uk', empty: 'da'},
  {header: 'Ejendomme', required: true, values: 'Compliance import: Property names, ; between them',
    empty: 'Compliance import: Error'},
  {header: 'Timeregistrering', required: false, values: 'Ja, Nej', empty: 'Nej'},
  {header: '48 t-periode', required: false, values: '4, 12', empty: 'Compliance import: None'},
];

/** "Navn på ejendom": the template's placeholder, used by the example when the tenant has no property. */
export const EXAMPLE_PROPERTY_PLACEHOLDER = 'Navn på ejendom';

/**
 * "Prøv med eksempelfilen": eight made-up workers on one property. Six are Klar (one of them in the group "Foder",
 * which a tenant usually does not have, to show "Opret Foder"); row 8 has a wrong mobile number and row 9 no hire date,
 * so step 2 shows errors too. In the columns' order.
 */
export function exampleRows(property: string): string[][] {
  return [
    ['Birthe', 'Skov', '+45 20 11 22 33', 'birthe@example.com', '1001', '01-03-2026', 'Medarbejder', 'Foder', 'da',
      property, 'Nej', '4'],
    ['Ion', 'Rusu', '+40 723 556 677', '', '1002', '15-01-2026', 'Medarbejder', '', 'en', property, 'Nej', '12'],
    ['Oksana', 'Melnyk', '+380 67 123 4567', '', '1003', '01-02-2026', 'Medarbejder', '', 'en', property, 'Nej', '4'],
    ['Anders', 'Holm', '20 44 55 66', 'anders@example.com', '1004', '01-08-2025', 'Medarbejder', '', 'da', property,
      'Nej', '4'],
    ['Piotr', 'Nowak', '+48 512 345 678', '', '1005', '01-04-2026', 'Medarbejder', '', 'en', property, 'Nej', '4'],
    ['Sofie', 'Krogh', '20 77 88 99', '', '1006', '01-05-2026', 'Medarbejder', '', 'da', property, 'Nej', '12'],
    ['Jonas', 'Berg', '1234', '', '1007', '01-06-2026', 'Medarbejder', '', 'da', property, 'Nej', '4'],
    ['Maria', 'Popescu', '+40 745 000 111', '', '1008', '', 'Medarbejder', '', 'en', property, 'Nej', '4'],
  ];
}

/** The example as the CSV "Hent skabelon (CSV)" gives: UTF-8 with BOM, semicolons, the headers in row 1. */
export function exampleFile(property: string): File {
  const field = (value: string) => /[;"\r\n]/.test(value) ? `"${value.replace(/"/g, '""')}"` : value;
  const lines = [IMPORT_COLUMNS.map(c => c.header), ...exampleRows(property)]
    .map(cells => cells.map(field).join(';'));
  return new File(['\uFEFF' + lines.join('\r\n') + '\r\n'], 'medarbejdere-eksempel.csv', {type: 'text/csv'});
}

/** The status chip of a row: its class and its text. */
const STATUS_CHIPS: Record<WorkerImportStatus, {css: string; key: string}> = {
  ok: {css: 'badge-success', key: 'Compliance import: Ready'},
  error: {css: 'badge-error', key: 'Compliance import: Error'},
  exists: {css: 'badge-warning', key: 'Compliance import: Already exists'},
};

/**
 * "Importér medarbejdere" (N6, spec 2026-12-26-compliance-worker-import-n6-design.md): "1 Vælg fil", "2 Tjek rækker"
 * (the server's dry run, which writes nothing) and "3 Færdig" (the commit, R9's Opret per row). The dialog keeps the
 * chosen file and posts it to both calls; "Opret ‹gruppe›" uses Grupper's "Ny gruppe" (R11) and checks the file again.
 * No welcome SMS (X4).
 */
@Component({
  selector: 'app-compliance-worker-import-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, MatIcon, TranslatePipe],
  templateUrl: './import-dialog.component.html',
})
export class ComplianceWorkerImportDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceWorkerImportDialogComponent, WorkerImportDialogResult>>(MatDialogRef);
  private service = inject(ComplianceWorkersService);
  private groupsService = inject(ComplianceWorkerGroupsService);
  /** For the example's property; read only when the example is asked for. */
  private injector = inject(Injector);

  readonly columns = IMPORT_COLUMNS;
  readonly exampleRowCount = exampleRows('').length;
  readonly steps: {step: WorkerImportStep; key: string}[] = [
    {step: 'file', key: 'Compliance import: 1 Choose file'},
    {step: 'check', key: 'Compliance import: 2 Check rows'},
    {step: 'done', key: 'Compliance import: 3 Done'},
  ];
  readonly day = dayText;
  readonly period = referencePeriodText;

  step: WorkerImportStep = 'file';
  file: File | null = null;
  preview: WorkerImportPreviewModel | null = null;
  result: WorkerImportResultModel | null = null;
  busy = false;
  /** The group "Opret ‹gruppe›" is creating, or null. */
  creatingGroup: string | null = null;
  error: string | null = null;
  dragging = false;

  get rows(): WorkerImportRowModel[] {
    return this.preview?.rows ?? [];
  }

  get counts(): Record<WorkerImportStatus, number> {
    return importCounts(this.rows);
  }

  get unknownGroups(): string[] {
    return importUnknownGroups(this.rows);
  }

  /** The rows step 3 lists: those the commit could not create, or created only in part. */
  get failures(): WorkerImportRowResultModel[] {
    return (this.result?.results ?? []).filter(r => r.outcome === 'failed' || r.outcome === 'partial');
  }

  isDone(step: WorkerImportStep): boolean {
    return this.steps.findIndex(s => s.step === step) < this.steps.findIndex(s => s.step === this.step);
  }

  chip(status: WorkerImportStatus): {css: string; key: string} {
    return STATUS_CHIPS[status];
  }

  onFileInput(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (file) {
      this.choose(file);
    }
  }

  onDragOver(event: DragEvent): void {
    event.preventDefault();
    this.dragging = true;
  }

  onDrop(event: DragEvent): void {
    event.preventDefault();
    this.dragging = false;
    const file = event.dataTransfer?.files?.[0];
    if (file) {
      this.choose(file);
    }
  }

  /** "Vælg fil": the dry run of the file; on success step 2. */
  choose(file: File): void {
    this.file = file;
    this.check();
  }

  /**
   * "Prøv med eksempelfilen": the example on the tenant's first property goes through the dry run like a chosen file,
   * so step 2 shows it; nothing is created until "Importér ‹n› medarbejdere".
   */
  tryExample(): void {
    if (this.busy) {
      return;
    }
    this.busy = true;
    this.error = null;
    this.injector.get(BackendConfigurationPnPropertiesService).getAllPropertiesDictionary().pipe(
      map(r => (r?.success && r.model?.[0]?.name) || EXAMPLE_PROPERTY_PLACEHOLDER),
      catchError(() => of(EXAMPLE_PROPERTY_PLACEHOLDER)),
      // The error interceptor may complete without a value.
      defaultIfEmpty(EXAMPLE_PROPERTY_PLACEHOLDER),
    ).subscribe(property => {
      this.busy = false;
      this.choose(exampleFile(property));
    });
  }

  /** The dry run of the chosen file (also after "Opret ‹gruppe›"). */
  check(): void {
    if (!this.file || this.busy) {
      return;
    }
    this.busy = true;
    this.error = null;
    this.service.importDryRun(this.file).pipe(requireSuccess(), finalize(() => (this.busy = false))).subscribe({
      next: r => {
        this.preview = r.model;
        this.step = 'check';
      },
      error: e => (this.error = complianceErrorText(e)),
    });
  }

  /** "Opret ‹gruppe›" (R11 "Ny gruppe"), then the rows are checked again. */
  createGroup(name: string): void {
    if (this.creatingGroup || this.busy) {
      return;
    }
    this.creatingGroup = name;
    this.error = null;
    this.groupsService.create({name, description: null}).pipe(requireSuccess(),
      finalize(() => (this.creatingGroup = null))).subscribe({
      next: () => this.check(),
      error: e => (this.error = complianceErrorText(e)),
    });
  }

  /** "Vælg en anden fil". */
  chooseAnother(): void {
    this.step = 'file';
    this.file = null;
    this.preview = null;
    this.error = null;
  }

  /** "Importér ‹n› medarbejdere". */
  commit(): void {
    if (!this.file || this.busy || this.counts.ok === 0) {
      return;
    }
    this.busy = true;
    this.error = null;
    // Esc or the backdrop mid-commit would close without the result, so the list would not reload.
    this.dialogRef.disableClose = true;
    this.service.importCommit(this.file).pipe(requireSuccess(), finalize(() => {
      this.busy = false;
      this.dialogRef.disableClose = false;
    })).subscribe({
      next: r => {
        this.result = r.model;
        this.step = 'done';
      },
      error: e => (this.error = complianceErrorText(e)),
    });
  }

  downloadTemplate(format: 'xlsx' | 'csv'): void {
    this.service.importTemplate(format).subscribe({
      next: blob => saveAs(blob, `medarbejdere-skabelon.${format}`),
      error: e => (this.error = complianceErrorText(e)),
    });
  }

  /** "Luk" / "Annullér": the page reloads when anything was created. */
  close(): void {
    const importedSiteIds = (this.result?.results ?? [])
      .filter(r => r.outcome === 'imported' && r.siteId != null).map(r => r.siteId as number);
    this.dialogRef.close(this.result ? {importedSiteIds} : undefined);
  }
}
