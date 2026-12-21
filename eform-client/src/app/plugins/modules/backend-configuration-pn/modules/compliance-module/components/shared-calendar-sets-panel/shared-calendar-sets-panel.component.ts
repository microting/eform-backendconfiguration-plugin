import {Component, DestroyRef, EventEmitter, Input, OnChanges, Output, computed, inject, signal} from '@angular/core';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {SharedCalendarRowModel} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';

const SAVE_ERROR = 'Compliance module: The calendar sets could not be saved';

/** The names of the row's sets with these ids, in the order of the ids. */
export function sharedCalendarSetNames(row: SharedCalendarRowModel, ids: number[]): string[] {
  return ids
    .map(id => row.sets.find(s => s.controlSetId === id)?.name)
    .filter((name): name is string => !!name);
}

/**
 * "Opsæt kalender": the property's control sets as checkboxes, the ones its shared calendar shows now checked. "Gem"
 * needs at least one set checked; all sets checked is saved as no choice, so the calendar keeps following sets added
 * later. After a save the panel says which sets the calendar shows (the server's answer: a chosen set that lost its
 * controls drops out) and emits them. The row's own `shownSetIds` is the parent's to update.
 */
@Component({
  selector: 'app-compliance-shared-calendar-sets-panel',
  imports: [TranslatePipe],
  templateUrl: './shared-calendar-sets-panel.component.html',
})
export class ComplianceSharedCalendarSetsPanelComponent implements OnChanges {
  private service = inject(ComplianceSharedCalendarsService);
  private translate = inject(TranslateService);
  private destroyRef = inject(DestroyRef);

  @Input({required: true}) row!: SharedCalendarRowModel;
  @Output() saved = new EventEmitter<number[]>();

  readonly checked = signal<ReadonlySet<number>>(new Set());
  readonly busy = signal(false);
  readonly canSave = computed(() => !this.busy() && this.checked().size > 0);
  readonly error = signal<string | null>(null);
  /** The sentence after a save: "Kalenderen for Ejendom A viser nu: Miljøtilsyn." */
  readonly result = signal<string | null>(null);

  ngOnChanges(): void {
    this.checked.set(new Set(this.row.shownSetIds));
    this.error.set(null);
    this.result.set(null);
  }

  toggle(setId: number, on: boolean): void {
    const next = new Set(this.checked());
    if (on) {
      next.add(setId);
    } else {
      next.delete(setId);
    }
    this.checked.set(next);
    this.result.set(null);
  }

  save(): void {
    if (!this.canSave()) {
      return;
    }
    // In the row's order, so the request does not depend on the order the boxes were ticked in.
    const ids = this.row.sets.map(s => s.controlSetId).filter(id => this.checked().has(id));
    this.busy.set(true);
    this.error.set(null);
    this.result.set(null);
    this.service.saveSets(this.row.propertyId, ids.length === this.row.sets.length ? [] : ids).pipe(
      requireSuccess(),
      finalize(() => this.busy.set(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: answer => this.done(answer.model ?? []),
      error: e => this.error.set(complianceErrorText(e, SAVE_ERROR)),
    });
  }

  private done(shownIds: number[]): void {
    this.checked.set(new Set(shownIds));
    this.result.set(this.translate.instant('Compliance module: Calendar shows now',
      {property: this.row.propertyName, sets: sharedCalendarSetNames(this.row, shownIds).join(', ')}));
    this.saved.emit(shownIds);
  }
}
