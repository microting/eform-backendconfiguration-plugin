import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {MatCard} from '@angular/material/card';
import {RouterLink} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, Subscription, finalize} from 'rxjs';
import {OperationResult} from 'src/app/common/models';
import {ARCHIVE_FILES_URL, SavedControlReportModel} from '../../models/compliance-reports.models';
import {danishDate} from '../../models/compliance-rollouts.models';
import {complianceErrorText, requireAnswer} from '../../services/compliance-errors';
import {complianceErrorMessage} from '../../services/compliance-templates.service';
import {ComplianceReportsService, REPORTS_LOAD_ERROR} from '../../services/compliance-reports.service';

/**
 * "Gemt i Arkivet (n)": the saved reports, newest first. Per report its next update; per property and year how often
 * the file was updated and up to which day, "Afsluttet" for a finished year, and "Åbn i Arkivet" (the archive's
 * `?file=` deep link). "Stop opdatering" / "Opdater hver måned" reads the list again. "Opdater hver måned" is offered
 * only when the server says it would accept it (`mayAutoUpdate`). A stopped report shows the server's text. "Slet"
 * stops the updates and keeps the files. A report with fewer files than in-scope properties says "n af m ejendomme".
 * Refusals are shown as they come.
 */
@Component({
  selector: 'app-compliance-saved-reports-list',
  imports: [MatCard, RouterLink, TranslatePipe],
  templateUrl: './saved-reports-list.component.html',
})
export class ComplianceSavedReportsListComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceReportsService);

  readonly archiveUrl = ARCHIVE_FILES_URL;
  readonly formatDate = danishDate;

  reports: SavedControlReportModel[] = [];
  /** The report a toggle or a delete is running for. */
  busyId: number | null = null;
  error: string | null = null;

  private loadSub?: Subscription;

  ngOnInit(): void {
    this.load();
  }

  ngOnDestroy(): void {
    this.loadSub?.unsubscribe();
  }

  /** Fewer files than in-scope properties: a save was cut short, or a property was not reached yet. */
  isMissingFiles(report: SavedControlReportModel): boolean {
    return report.archivedFiles != null && report.expectedFiles != null && report.archivedFiles < report.expectedFiles;
  }

  /** A report the page just saved goes first; one with the same id is replaced. */
  add(report: SavedControlReportModel): void {
    this.reports = [report, ...this.reports.filter(r => r.id !== report.id)];
  }

  toggle(report: SavedControlReportModel): void {
    this.run(report, this.service.setAutoUpdate(report.id, !report.autoUpdate), () => this.load());
  }

  delete(report: SavedControlReportModel): void {
    this.run(report, this.service.delete(report.id), () => (this.reports = this.reports.filter(r => r.id !== report.id)));
  }

  private run(report: SavedControlReportModel, call: Observable<OperationResult>, done: () => void): void {
    if (this.busyId != null) {
      return;
    }
    this.busyId = report.id;
    this.error = null;
    call.pipe(requireAnswer(), finalize(() => (this.busyId = null))).subscribe({
      next: result => {
        if (result?.success) {
          done();
        } else {
          this.error = complianceErrorText(result);
        }
      },
      error: e => (this.error = complianceErrorText(e)),
    });
  }

  private load(): void {
    this.loadSub?.unsubscribe();
    this.loadSub = this.service.getSaved().pipe(requireAnswer()).subscribe({
      next: result => {
        if (!result?.success) {
          this.error = complianceErrorMessage(result) ?? REPORTS_LOAD_ERROR;
          return;
        }
        this.reports = result.model ?? [];
      },
      error: e => (this.error = complianceErrorMessage(e) ?? REPORTS_LOAD_ERROR),
    });
  }
}
