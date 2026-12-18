import {Component, EventEmitter, Input, OnChanges, Output, SimpleChanges, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {
  ControlAppliesTo,
  ControlRepeatType,
  ControlSetListItemModel,
  ControlSetModel,
  ControlSetTemplateModel,
} from '../../models/compliance-control-sets.models';
import {ComplianceTemplateListItemModel, ControlTemplateType} from '../../models/compliance-templates.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {complianceErrorText} from '../../services/compliance-errors';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';

export const APPLIES_TO_LABELS: Record<ControlAppliesTo, string> = {
  [ControlAppliesTo.Property]: 'Compliance module: The property',
  [ControlAppliesTo.EachStable]: 'Compliance module: Each stable',
  [ControlAppliesTo.EachRoom]: 'Compliance module: Each room',
  [ControlAppliesTo.EachOutdoor]: 'Compliance module: Each outdoor',
};

export interface FallbackOption {
  /** Translation key. */
  label: string;
  repeatType: ControlRepeatType;
  repeatEvery: number;
}

/** The fallback rhythms the server accepts (ControlSetValidator.Fallbacks), "Hver måned" being its default. */
export const FALLBACK_OPTIONS: FallbackOption[] = [
  {label: 'Compliance module: Every week', repeatType: ControlRepeatType.Week, repeatEvery: 1},
  {label: 'Compliance module: Every 2nd week', repeatType: ControlRepeatType.Week, repeatEvery: 2},
  {label: 'Compliance module: Every 3rd week', repeatType: ControlRepeatType.Week, repeatEvery: 3},
  {label: 'Compliance module: Every 4th week', repeatType: ControlRepeatType.Week, repeatEvery: 4},
  {label: 'Every month', repeatType: ControlRepeatType.Month, repeatEvery: 1},
  {label: 'Compliance module: Every 3rd month', repeatType: ControlRepeatType.Month, repeatEvery: 3},
  {label: 'Compliance module: Every 6th month', repeatType: ControlRepeatType.Month, repeatEvery: 6},
  {label: 'Compliance module: Every year', repeatType: ControlRepeatType.Year, repeatEvery: 1},
];

const fallbackKey = (type: number | null, every: number | null): string => `${type}:${every}`;

/**
 * One set of "Program": its templates with "Gælder for", "Rytme" (the server's text, with the field that drives it)
 * and "Felter". A template whose fields are all "Altid" asks for "Reserverytme" (the server stores "Hver måned" for
 * it by default). Every change sends the whole list and reads the set again. A locked Microting set is read-only:
 * no edit actions, only "Kopiér til egen". "Udrul til ejendomme" is offered for every set.
 */
@Component({
  selector: 'app-compliance-set-editor',
  imports: [FormsModule, MatIcon, MatIconButton, MatTooltip, TranslatePipe],
  templateUrl: './set-editor.component.html',
})
export class ComplianceSetEditorComponent implements OnChanges {
  private service = inject(ComplianceControlSetsService);
  private templatesService = inject(ComplianceTemplatesService);

  /** The set as the list shows it (its id, lock and "updated since the last run"). */
  @Input({required: true}) set!: ControlSetListItemModel;
  /** The set's list or one of its rows changed. */
  @Output() changed = new EventEmitter<void>();
  /** "Kopiér til egen" made this set. */
  @Output() copied = new EventEmitter<number>();
  /** The set was deleted. */
  @Output() deleted = new EventEmitter<void>();
  /** "Udrul til ejendomme". */
  @Output() rollout = new EventEmitter<ControlSetModel>();

  readonly appliesToOptions = [
    ControlAppliesTo.Property, ControlAppliesTo.EachStable, ControlAppliesTo.EachRoom, ControlAppliesTo.EachOutdoor,
  ].map(value => ({value, label: APPLIES_TO_LABELS[value]}));
  readonly appliesToLabels = APPLIES_TO_LABELS;
  readonly fallbackOptions = FALLBACK_OPTIONS.map(o => ({...o, key: fallbackKey(o.repeatType, o.repeatEvery)}));

  model: ControlSetModel | null = null;
  /** The scheduled controls that can be added. */
  available: ComplianceTemplateListItemModel[] = [];
  addTemplateId: number | null = null;
  addAppliesTo = ControlAppliesTo.Property;
  confirmingDelete = false;
  saving = false;
  error: string | null = null;

  get readOnly(): boolean {
    return !!this.model?.isLocked || this.set?.isLocked;
  }

  /** A new list item for the same set (the page reads the list again) keeps the editor as it is. */
  ngOnChanges(changes: SimpleChanges): void {
    const previous = changes['set']?.previousValue as ControlSetListItemModel | undefined;
    if (previous?.id !== this.set.id) {
      this.confirmingDelete = false;
      this.model = null;
      this.load();
    }
  }

  private load(): void {
    this.error = null;
    this.service.getSet(this.set.id).subscribe(result => {
      if (result?.success && result.model) {
        this.model = result.model;
        if (!this.readOnly && !this.available.length) {
          this.loadAvailable();
        }
      } else {
        this.showError(result);
      }
    });
  }

  private loadAvailable(): void {
    this.templatesService.getTemplates({type: ControlTemplateType.ScheduledControl}).subscribe(result => {
      if (result?.success) {
        this.available = result.model ?? [];
      }
    });
  }

  fallbackOf(row: ControlSetTemplateModel): string {
    return fallbackKey(row.fallbackRepeatType, row.fallbackRepeatEvery);
  }

  onAppliesTo(row: ControlSetTemplateModel, appliesTo: ControlAppliesTo): void {
    this.replaceRow(row, {appliesTo});
  }

  onFallback(row: ControlSetTemplateModel, key: string): void {
    const option = this.fallbackOptions.find(o => o.key === key);
    if (option) {
      this.replaceRow(row, {fallbackRepeatType: option.repeatType, fallbackRepeatEvery: option.repeatEvery});
    }
  }

  private replaceRow(row: ControlSetTemplateModel, patch: Partial<ControlSetTemplateModel>): void {
    this.saveList(this.rows().map(r => r === row ? {...r, ...patch} : r));
  }

  move(index: number, by: number): void {
    const rows = this.rows();
    const target = index + by;
    if (target < 0 || target >= rows.length) {
      return;
    }
    [rows[index], rows[target]] = [rows[target], rows[index]];
    this.saveList(rows);
  }

  remove(index: number): void {
    this.saveList(this.rows().filter((_, i) => i !== index));
  }

  add(): void {
    const template = this.available.find(t => t.id === this.addTemplateId);
    if (!template) {
      return;
    }
    this.saveList([...this.rows(), {
      controlTemplateId: template.id, templateName: template.name, sortOrder: this.rows().length,
      appliesTo: this.addAppliesTo, fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: '',
      fieldCount: template.fieldCount,
    }]);
    this.addTemplateId = null;
    this.addAppliesTo = ControlAppliesTo.Property;
  }

  copy(): void {
    this.error = null;
    this.service.copySet(this.set.id).subscribe({
      next: result => result?.success ? this.copied.emit(result.model) : this.showError(result),
      error: e => this.showError(e),
    });
  }

  confirmDelete(): void {
    this.confirmingDelete = false;
    this.service.deleteSet(this.set.id).subscribe({
      next: result => result?.success ? this.deleted.emit() : this.showError(result),
      error: e => this.showError(e),
    });
  }

  private rows(): ControlSetTemplateModel[] {
    return [...(this.model?.templates ?? [])];
  }

  private saveList(rows: ControlSetTemplateModel[]): void {
    if (this.readOnly || this.saving) {
      return;
    }
    this.error = null;
    this.saving = true;
    this.service.replaceTemplates(this.set.id, rows.map((r, i) => ({...r, sortOrder: i}))).subscribe({
      next: result => {
        this.saving = false;
        if (result?.success) {
          this.load();
          this.changed.emit();
        } else {
          this.showError(result);
        }
      },
      error: e => {
        this.saving = false;
        this.showError(e);
      },
    });
  }

  private showError(error: unknown): void {
    this.error = complianceErrorText(error);
  }
}
