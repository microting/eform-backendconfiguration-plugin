import {Component, Input} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';
import {ControlChange, ControlPreviewRowModel} from '../../models/compliance-rollouts.models';

export type PreviewGroupKey = 'new' | 'changed' | 'unchanged' | 'leftOut' | 'skipped';

export interface PreviewGroup {
  key: PreviewGroupKey;
  /** Translation key. */
  label: string;
  rows: ControlPreviewRowModel[];
}

const GROUPS: {key: PreviewGroupKey; label: string; change: ControlChange | null}[] = [
  {key: 'new', label: 'Compliance module: New', change: ControlChange.New},
  {key: 'changed', label: 'Compliance module: Changed', change: ControlChange.Changed},
  {key: 'unchanged', label: 'Compliance module: Unchanged', change: ControlChange.Unchanged},
  {key: 'leftOut', label: 'Compliance module: Left out', change: ControlChange.LeftOut},
  {key: 'skipped', label: 'Compliance module: Skipped', change: null},
];

/** The rows of a preview by what a run would do with them, in the order Ny, Ændret, Uændret, Udeladt, Springes over. */
export function groupPreview(rows: ControlPreviewRowModel[]): PreviewGroup[] {
  return GROUPS.map(g => ({key: g.key, label: g.label, rows: rows.filter(r => (r.change ?? null) === g.change)}));
}

/**
 * "Forhåndsvisning": what a run would do, grouped as Ny, Ændret, Uændret, Udeladt and Springes over, each control
 * with its property, the server's details (the rhythm, what changes, "Med i udrulningen igen", whether a left-out
 * task is deleted) or skip reason, and "Overskriver en lokal ændring" where a change would undo an edit made in the
 * task list. Writes nothing.
 */
@Component({
  selector: 'app-compliance-rollout-preview',
  imports: [TranslatePipe],
  templateUrl: './rollout-preview.component.html',
})
export class ComplianceRolloutPreviewComponent {
  groups: PreviewGroup[] = groupPreview([]);

  @Input({required: true}) set rows(rows: ControlPreviewRowModel[]) {
    this.groups = groupPreview(rows ?? []);
  }

  reasons(row: ControlPreviewRowModel): string {
    return [row.skippedReason, ...(row.details ?? [])].filter(Boolean).join(' · ');
  }
}
