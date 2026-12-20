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
  statusTone,
  toneBadge,
} from '../../models/compliance-status.models';

/**
 * One set in the Status table, as that table's <tbody> (so every row shares the table's columns): the set's row and,
 * while it is open, "Træ pr. ejendom": property (name · CHR) → group → area → control. The set row opens and closes
 * the tree (`toggle`); property and group rows fold; a control's "Udført" opens its rounds (`openRounds`). Each row
 * carries its tone (`data-tone`) and depth (`data-depth`), which the workspace styles colour and indent. An area the
 * set expects but the property lacks is grey dashed and comes last in its group.
 */
@Component({
  selector: 'tbody[app-compliance-status-set-tree]',
  imports: [NgTemplateOutlet, MatIcon, TranslatePipe],
  templateUrl: './status-set-tree.component.html',
})
export class ComplianceStatusSetTreeComponent {
  @Input({required: true}) row!: ControlStatusSetRowModel;
  /** The set's tree, once loaded; shown while `open`. */
  @Input() tree: ControlStatusSetModel | null = null;
  @Input() open = false;
  @Output() toggle = new EventEmitter<void>();
  @Output() openRounds = new EventEmitter<ControlStatusControlModel>();

  readonly tone = statusTone;
  readonly toneBadge = toneBadge;

  /** Folded property and group rows, by propertyKey / groupKey. */
  private folded = new Set<string>();

  propertyKey(property: ControlStatusPropertyModel): string {
    return `p:${property.id}`;
  }

  groupKey(property: ControlStatusPropertyModel, group: ControlStatusGroupModel): string {
    return `g:${property.id}:${group.folderId}`;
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
