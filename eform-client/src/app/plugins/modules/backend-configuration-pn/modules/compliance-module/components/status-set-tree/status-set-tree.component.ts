import {Component, EventEmitter, Input, Output} from '@angular/core';
import {NgTemplateOutlet} from '@angular/common';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {
  ControlStatusAreaModel,
  ControlStatusControlModel,
  ControlStatusGroupModel,
  ControlStatusPropertyModel,
  ControlStatusSetModel,
  ControlStatusSetRowModel,
  percentText,
  statusTone,
  toneBadge,
} from '../../models/compliance-status.models';

/** The Status table's column count (the header of both pages). */
export const STATUS_COLUMNS = 9;

/**
 * The Status table's rows, as a <tbody> (so every row shares the table's columns). With `row`: the set's row, which
 * drills into the set's page (`choose`). With `tree`, on the set's page: "Træ pr. ejendom": property (name · CHR)
 * → group → area → control. Property and group rows fold (`expandAll` / `collapseAll` fold them all); a control's "Udført" opens its rounds (`openRounds`). Each row
 * carries its tone (`data-tone`) and depth (`data-depth`), which the workspace styles colour and indent. An area the
 * set expects but the property lacks is grey dashed and comes last in its group.
 */
@Component({
  selector: 'tbody[app-compliance-status-set-tree]',
  imports: [NgTemplateOutlet, MatIcon, TranslatePipe],
  templateUrl: './status-set-tree.component.html',
})
export class ComplianceStatusSetTreeComponent {
  /** The set's row (the list of sets); give `row` or `tree`, not both. */
  @Input() row: ControlStatusSetRowModel | null = null;
  /** The open set's tree (the set's own page), once loaded. */
  @Input() tree: ControlStatusSetModel | null = null;
  /** The set row (or its chevron) was chosen: the list drills into the set's page. */
  @Output() choose = new EventEmitter<void>();
  @Output() openRounds = new EventEmitter<ControlStatusControlModel>();

  readonly tone = statusTone;
  readonly toneBadge = toneBadge;
  readonly percentText = percentText;
  /** The table's columns (name plus the seven number columns plus the chevron). */
  readonly columns = STATUS_COLUMNS;

  /** Folded property and group rows, by propertyKey / groupKey. */
  private folded = new Set<string>();

  propertyKey(property: ControlStatusPropertyModel): string {
    return `p:${property.id}`;
  }

  groupKey(property: ControlStatusPropertyModel, group: ControlStatusGroupModel): string {
    return `g:${property.id}:${group.folderId}`;
  }

  /** "Fold alle ud": every property and group row open. */
  expandAll(): void {
    this.folded.clear();
  }

  /** "Fold alle sammen": every property row folded (its groups and controls go with it). */
  collapseAll(): void {
    for (const property of this.tree?.properties ?? []) {
      this.folded.add(this.propertyKey(property));
    }
  }

  isOpen(key: string): boolean {
    return !this.folded.has(key);
  }

  fold(key: string): void {
    if (!this.folded.delete(key)) {
      this.folded.add(key);
    }
  }

  /** The group's areas, the missing ones last (each part in the server's order). */
  areas(group: ControlStatusGroupModel): ControlStatusAreaModel[] {
    return [...group.areas.filter(a => !a.missing), ...group.areas.filter(a => a.missing)];
  }
}
