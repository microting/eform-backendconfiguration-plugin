import {Component, OnInit, inject} from '@angular/core';
import {
  MAT_DIALOG_DATA,
  MatDialog,
  MatDialogActions,
  MatDialogContent,
  MatDialogRef,
  MatDialogTitle,
} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, filter} from 'rxjs';
import {ComplianceFieldModel, ControlTemplateType, FieldRuleAction} from '../../models/compliance-templates.models';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';

/** "Ny tjekliste" (create), "Kopiér som …" (copy) or the editor's "Skift type" (switch). */
export type TemplateTypeDialogMode = 'create' | 'copy' | 'switch';

export interface TemplateTypeDialogData {
  mode: TemplateTypeDialogMode;
  /** Copy: the source's name, for the title. */
  name?: string;
  /** Switch: the template's type now, which is not offered again. */
  currentType?: ControlTemplateType;
  /** Copy and switch: the fields the chosen type must fit. Left out in copy mode, they are read from templateId. */
  fields?: ComplianceFieldModel[];
  templateId?: number;
}

export interface TemplateTypeCard {
  type: ControlTemplateType;
  icon: string;
  label: string;
  description: string;
  examples: string;
}

/** The types offered, as Skallen's type cards. The eBoard task is not offered until EB3. */
export const TEMPLATE_TYPE_CARDS: TemplateTypeCard[] = [
  {
    type: ControlTemplateType.ScheduledControl, icon: 'event_repeat', label: 'Compliance module: Scheduled control',
    description: 'Compliance logbook: Scheduled control description', examples: 'Compliance logbook: Scheduled control examples',
  },
  {
    type: ControlTemplateType.Logbook, icon: 'edit_note', label: 'Compliance module: Logbook',
    description: 'Compliance logbook: Logbook description', examples: 'Compliance logbook: Logbook examples',
  },
];

/** Why a type card can not be chosen: a translation key and its values. */
export type TypeCardReason = {key: string; params?: Record<string, string>};

export const CURRENT_TYPE_REASON = 'Compliance logbook: This is the current type.';
export const NO_REMINDERS_REASON = 'Compliance logbook: A logbook cannot send reminders: {{fields}}';

/** The label a reason names a field by: its first text with a label, else its type. */
function fieldName(field: ComplianceFieldModel): string {
  return field.texts.find(t => t.label?.trim())?.label?.trim() ?? field.fieldType;
}

/**
 * Why a card can not be chosen, as a translation key and its values; null when it can. A Logbook takes every field a
 * scheduled control takes, but no "Send påmindelse" rule (the server refuses it the same way).
 */
export function typeCardReason(type: ControlTemplateType, fields: ComplianceFieldModel[],
                               currentType?: ControlTemplateType): TypeCardReason | null {
  if (type === currentType) {
    return {key: CURRENT_TYPE_REASON};
  }
  if (type === ControlTemplateType.Logbook) {
    const reminders = fields.filter(f => !f.retired && f.rules.some(r => r.action === FieldRuleAction.SendReminder));
    if (reminders.length) {
      const names = reminders.map(fieldName);
      return {key: NO_REMINDERS_REASON, params: {fields: names.slice(0, 2).join(', ') + (names.length > 2 ? ' …' : '')}};
    }
  }
  return null;
}

/**
 * "Hvilken type tjekliste?": one card per type with what it is for. Closes with the chosen type, or nothing on
 * "Annullér". Opened only while logbooks are on (ComplianceFeatureFlagsStore).
 */
@Component({
  selector: 'app-compliance-template-type-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, MatIcon, TranslatePipe],
  templateUrl: './template-type-dialog.component.html',
})
export class ComplianceTemplateTypeDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceTemplateTypeDialogComponent, ControlTemplateType>>(MatDialogRef);
  private service = inject(ComplianceTemplatesService);
  readonly data = inject<TemplateTypeDialogData>(MAT_DIALOG_DATA);
  readonly cards = TEMPLATE_TYPE_CARDS;

  fields: ComplianceFieldModel[] = this.data.fields ?? [];
  /** The fields are known (a copy reads them first); until then no card can be chosen. */
  loaded = this.data.mode === 'create' || !!this.data.fields || this.data.templateId == null;

  ngOnInit(): void {
    if (this.loaded) {
      return;
    }
    this.service.getTemplate(this.data.templateId).subscribe({
      next: result => {
        this.fields = result?.success ? result.model?.fields ?? [] : [];
        this.loaded = !!result?.success;
      },
    });
  }

  get titleKey(): string {
    switch (this.data.mode) {
      case 'copy':
        return 'Compliance logbook: Copy "{{name}}" as …';
      case 'switch':
        return 'Compliance logbook: Change type';
      default:
        return 'Compliance logbook: Which type of checklist?';
    }
  }

  get leadKey(): string {
    return this.data.mode === 'copy'
      ? 'Compliance logbook: The copy is a new template. The original is not touched.'
      : 'Compliance logbook: The type decides where the checklist is used and which fields it can have.';
  }

  reason(card: TemplateTypeCard): TypeCardReason | null {
    return typeCardReason(card.type, this.fields, this.data.mode === 'switch' ? this.data.currentType : undefined);
  }

  choose(card: TemplateTypeCard): void {
    if (this.loaded && !this.reason(card)) {
      this.dialogRef.close(card.type);
    }
  }

  cancel(): void {
    this.dialogRef.close();
  }
}

/** Opens the type dialog; emits only the chosen type ("Annullér" emits nothing). */
export function openTemplateTypeDialog(dialog: MatDialog, data: TemplateTypeDialogData): Observable<ControlTemplateType> {
  return dialog.open<ComplianceTemplateTypeDialogComponent, TemplateTypeDialogData, ControlTemplateType>(
    ComplianceTemplateTypeDialogComponent, {data, minWidth: 420, maxWidth: 560})
    .afterClosed().pipe(filter((type): type is ControlTemplateType => type != null));
}
