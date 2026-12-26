import {Component, EventEmitter, Input, OnChanges, Output, SimpleChanges} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatDialogActions, MatDialogContent, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {
  WorkerCoverageCandidateModel,
  WorkerCoverageGapModel,
  WorkerCoverageModel,
  WorkerTakeoverChoice,
  WorkerTakeoverModel,
} from '../../../models/compliance-workers.models';

/** The pair key of a gap: one choice per group on a property. */
function pairKey(gap: {propertyId: number; tagId: number}): string {
  return `${gap.propertyId}-${gap.tagId}`;
}

/**
 * R10, "Vælg, hvem der overtager" / "En ejendom står uden Miljøteam": shown inside the Ophør or Redigér dialog in place
 * of its form when the server answers the save with the gaps it would leave. One row per gap with a select split into
 * "Har adgang til ‹ejendom›" and "Andre – får adgang". "Tilbage" returns to the form with the choices kept; the primary
 * button sends the choices (Miljøteam rows left empty may stay without one, M9); "… uden at tildele" is offered only
 * when every gap is a Miljøteam gap.
 */
@Component({
  selector: 'app-compliance-worker-takeover',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './takeover.component.html',
})
export class ComplianceWorkerTakeoverComponent implements OnChanges {
  /** Ophør ("Overtag og ophør") or Redigér ("Overtag og gem"). */
  @Input() mode: 'resign' | 'save' = 'resign';
  /** The leaving worker's name, for the Miljøteam text. */
  @Input() leavingName = '';
  @Input() saving = false;
  @Input({required: true}) coverage!: WorkerCoverageModel;
  /** The choices made before ("Tilbage", or a second coverage refusal): kept where they still fit. */
  @Input() kept: WorkerTakeoverModel[] = [];
  /** "Tilbage", with the choices made so far. */
  @Output() back = new EventEmitter<WorkerTakeoverModel[]>();
  @Output() confirm = new EventEmitter<WorkerTakeoverChoice>();

  gaps: WorkerCoverageGapModel[] = [];
  /** Per gap: the candidates with access to its property, then the others. */
  private split = new Map<string, {withAccess: WorkerCoverageCandidateModel[]; others: WorkerCoverageCandidateModel[]}>();
  /** Per gap: the chosen successor's site id. */
  choices: Record<string, number | null> = {};

  ngOnChanges(changes: SimpleChanges): void {
    // Only new gaps or kept choices rebuild the rows: `saving` flipping must not reset what is chosen.
    if (!changes['coverage'] && !changes['kept']) {
      return;
    }
    this.gaps = this.coverage.gaps;
    this.split.clear();
    this.choices = {};
    const candidates = this.coverage.candidates;
    for (const gap of this.gaps) {
      const key = pairKey(gap);
      this.split.set(key, {
        withAccess: candidates.filter(c => c.propertyIds.includes(gap.propertyId)),
        others: candidates.filter(c => !c.propertyIds.includes(gap.propertyId)),
      });
      const previous = this.kept.find(t => pairKey(t) === key)?.successorSiteId;
      this.choices[key] = previous != null && candidates.some(c => c.siteId === previous) ? previous : null;
    }
  }

  readonly key = pairKey;

  get anyRequired(): boolean {
    return this.gaps.some(g => g.kind === 'required');
  }

  get miljoeteamGaps(): WorkerCoverageGapModel[] {
    return this.gaps.filter(g => g.kind === 'miljoeteam');
  }

  withAccess(gap: WorkerCoverageGapModel): WorkerCoverageCandidateModel[] {
    return this.split.get(pairKey(gap))?.withAccess ?? [];
  }

  others(gap: WorkerCoverageGapModel): WorkerCoverageCandidateModel[] {
    return this.split.get(pairKey(gap))?.others ?? [];
  }

  /** Every required gap has a successor, and at least one gap has one ("uden at tildele" covers none). */
  get canConfirm(): boolean {
    return !this.saving
      && this.gaps.every(g => g.kind !== 'required' || this.choices[pairKey(g)] != null)
      && this.gaps.some(g => this.choices[pairKey(g)] != null);
  }

  /** "Ophør/Gem uden at tildele": only when nothing but Miljøteam is left uncovered. */
  get canSkip(): boolean {
    return !this.anyRequired;
  }

  /** The rows with a successor chosen. */
  get takeovers(): WorkerTakeoverModel[] {
    return this.gaps
      .filter(g => this.choices[pairKey(g)] != null)
      .map(g => ({propertyId: g.propertyId, tagId: g.tagId, successorSiteId: this.choices[pairKey(g)]!}));
  }

  submit(): void {
    if (!this.canConfirm) {
      return;
    }
    const takeovers = this.takeovers;
    // Every required row has a successor, so a row without one is a Miljøteam row that may stay without (M9).
    this.confirm.emit({takeovers, skipMiljoeteam: takeovers.length < this.gaps.length});
  }

  skip(): void {
    if (this.canSkip && !this.saving) {
      this.confirm.emit({takeovers: [], skipMiljoeteam: true});
    }
  }
}
