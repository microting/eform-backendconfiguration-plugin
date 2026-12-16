import {Component, EventEmitter, Input, Output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {NgFor, NgIf} from '@angular/common';
import {TranslatePipe} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {AdhocGroupModel, AdhocWorkerModel} from '../../../../models';
import {AdhocRecipients, recipientDiff} from '../adhoc-task-panel/adhoc-task-panel.util';

/** One chip of the box: a group or a person, and whether it is new or about to be removed. */
export interface AdhocAssigneeChip {
  kind: 'group' | 'site';
  id: number;
  name: string;
  added: boolean;
  removed: boolean;
}

/**
 * "Tildelt" (Web 4): the pending recipients as chips (groups first), the removed ones struck through, and the
 * "Tilføj" picker with Grupper and a people search. Changes stay pending until Udsend (W24); the box only emits them.
 */
@Component({
  selector: 'app-adhoc-assignee-box',
  imports: [NgFor, NgIf, FormsModule, TranslatePipe, MatIcon],
  templateUrl: './adhoc-assignee-box.component.html',
})
export class AdhocAssigneeBoxComponent {
  @Input() current: AdhocRecipients = {siteIds: [], groupIds: []};
  @Input() pending: AdhocRecipients = {siteIds: [], groupIds: []};
  @Input() workers: AdhocWorkerModel[] = [];
  @Input() groups: AdhocGroupModel[] = [];
  @Input() disabled = false;
  @Output() pendingChange = new EventEmitter<AdhocRecipients>();

  pickerOpen = false;
  search = '';

  groupName(id: number): string {
    return this.groups.find((g) => g.id === id)?.name ?? `${id}`;
  }

  siteName(id: number): string {
    return this.workers.find((w) => w.workerId === id)?.displayName ?? `${id}`;
  }

  /** Pending recipients (new ones marked), then the removed ones; groups before people in each part. */
  get chips(): AdhocAssigneeChip[] {
    const diff = recipientDiff(this.current, this.pending);
    const chip = (kind: 'group' | 'site', id: number, removed: boolean): AdhocAssigneeChip => ({
      kind,
      id,
      name: kind === 'group' ? this.groupName(id) : this.siteName(id),
      added: !removed && (kind === 'group' ? diff.added.groupIds : diff.added.siteIds).includes(id),
      removed,
    });
    return [
      ...this.pending.groupIds.map((id) => chip('group', id, false)),
      ...this.pending.siteIds.map((id) => chip('site', id, false)),
      ...diff.removed.groupIds.map((id) => chip('group', id, true)),
      ...diff.removed.siteIds.map((id) => chip('site', id, true)),
    ];
  }

  get addedNames(): string {
    const diff = recipientDiff(this.current, this.pending);
    return [...diff.added.groupIds.map((id) => this.groupName(id)), ...diff.added.siteIds.map((id) => this.siteName(id))]
      .join(', ');
  }

  get removedNames(): string {
    const diff = recipientDiff(this.current, this.pending);
    return [...diff.removed.groupIds.map((id) => this.groupName(id)), ...diff.removed.siteIds.map((id) => this.siteName(id))]
      .join(', ');
  }

  get filteredWorkers(): AdhocWorkerModel[] {
    const needle = this.search.trim().toLocaleLowerCase('da');
    return needle
      ? this.workers.filter((w) => w.displayName.toLocaleLowerCase('da').includes(needle))
      : this.workers;
  }

  isGroupPending(id: number): boolean {
    return this.pending.groupIds.includes(id);
  }

  isSitePending(id: number): boolean {
    return this.pending.siteIds.includes(id);
  }

  togglePicker(): void {
    this.pickerOpen = !this.pickerOpen;
  }

  toggleGroup(id: number): void {
    this.emit({...this.pending, groupIds: toggle(this.pending.groupIds, id)});
  }

  toggleSite(id: number): void {
    this.emit({...this.pending, siteIds: toggle(this.pending.siteIds, id)});
  }

  remove(chip: AdhocAssigneeChip): void {
    if (chip.kind === 'group') {
      this.emit({...this.pending, groupIds: this.pending.groupIds.filter((id) => id !== chip.id)});
    } else {
      this.emit({...this.pending, siteIds: this.pending.siteIds.filter((id) => id !== chip.id)});
    }
  }

  private emit(next: AdhocRecipients): void {
    if (!this.disabled) {
      this.pendingChange.emit(next);
    }
  }
}

function toggle(ids: number[], id: number): number[] {
  return ids.includes(id) ? ids.filter((x) => x !== id) : [...ids, id];
}
