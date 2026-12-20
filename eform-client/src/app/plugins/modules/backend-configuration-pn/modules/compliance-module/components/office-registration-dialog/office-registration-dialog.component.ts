import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {
  OFFICE_NOTE_MAX_LENGTH,
  OfficeRegistrationAnswerModel,
  OfficeRegistrationFieldModel,
  OfficeRegistrationFormModel,
  OfficeRegistrationResultModel,
  isOfficeNumber,
} from '../../models/compliance-office-registration.models';
import {formatStartDate} from '../../models/compliance-planning.models';
import {localDateString} from '../../models/compliance-rollouts.models';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from '../../services/compliance-templates.service';
import {ComplianceOfficeRegistrationService} from '../../services/compliance-office-registration.service';
import {COMPLIANCE_NOW} from '../start-dialog/start-dialog.component';

export interface OfficeRegistrationDialogData {
  complianceId: number;
}

/** What the user has entered for one field; answerOf maps it to the wire format. */
interface AnswerState {
  /** Number, Text, Comment, Date and SingleSelect. */
  text: string;
  /** CheckBox. */
  checked: boolean;
  /** MultiSelect: the option keys ticked. */
  selected: Set<string>;
  deviation: boolean;
  deviationNote: string;
}

/** How a field is answered in the dialog: its SDK type, "Picture" (taken in the app) or "none" (not answerable). */
export type OfficeControlKind =
  'Number' | 'SingleSelect' | 'MultiSelect' | 'CheckBox' | 'Date' | 'Comment' | 'Text' | 'Picture' | 'none';

const TEXT_KINDS = new Set(['Number', 'SingleSelect', 'MultiSelect', 'CheckBox', 'Date', 'Comment']);

/** Shown when the round's form did not arrive (a refusal without a reason, or no answer at all). */
export const OFFICE_LOAD_ERROR = 'Compliance module: The round could not be loaded';

/**
 * "Udfør fra kontoret": registers one round for a worker. Shows the property, control and planned date; "Udført af"
 * (pre-selected with the worker who did the control most often), "Udført dato" (not after today) and an optional note;
 * then the round's fields as the app shows them, each with "Afvigelse" and its note. A Picture is only a note: the
 * photo is taken in the app. Registrer stays disabled while something the server would refuse is open, and posts
 * once. It closes with the server's result (follow-ups and warnings) for the Status tab to show and reload; a refusal
 * (such as 409 "busy") is shown here and the dialog stays open. The host's HttpErrorInterceptor retries 404, 409 and
 * 5xx and then completes without a value, so both calls also handle an answer that never comes.
 */
@Component({
  selector: 'app-compliance-office-registration-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './office-registration-dialog.component.html',
})
export class ComplianceOfficeRegistrationDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceOfficeRegistrationDialogComponent, OfficeRegistrationResultModel>>(
    MatDialogRef);
  private service = inject(ComplianceOfficeRegistrationService);
  readonly data = inject<OfficeRegistrationDialogData>(MAT_DIALOG_DATA);

  readonly today = localDateString(inject(COMPLIANCE_NOW)());
  readonly noteMaxLength = OFFICE_NOTE_MAX_LENGTH;
  readonly formatDate = formatStartDate;

  form: OfficeRegistrationFormModel | null = null;
  siteId: number | null = null;
  doneDate = this.today;
  note = '';
  answers: Record<number, AnswerState> = {};
  saving = false;
  error: string | null = null;

  ngOnInit(): void {
    this.service.get(this.data.complianceId).subscribe({
      next: result => {
        if (!result?.success) {
          this.fail(result, OFFICE_LOAD_ERROR);
          return;
        }
        const form = result.model;
        this.form = form;
        this.siteId = defaultWorker(form);
        this.answers = Object.fromEntries(form.fields.map(field => [field.fieldId,
          {text: '', checked: false, selected: new Set<string>(), deviation: false, deviationNote: ''}]));
      },
      error: e => this.fail(e, OFFICE_LOAD_ERROR),
      complete: () => {
        if (!this.form && !this.error) {
          this.error = OFFICE_LOAD_ERROR;
        }
      },
    });
  }

  get doneDateValid(): boolean {
    return !!this.doneDate && this.doneDate <= this.today;
  }

  /** Everything the server checks that the dialog can know: worker, date, required fields, numbers, deviation notes. */
  get canRegister(): boolean {
    const form = this.form;
    return !!form && !form.alreadyRegistered && !this.saving && this.siteId != null && this.doneDateValid
      && form.fields.every(field => this.fieldValid(field));
  }

  controlKind(field: OfficeRegistrationFieldModel): OfficeControlKind {
    if (field.fieldType === 'Picture') {
      return 'Picture';
    }
    if (!field.officeCanFill) {
      return 'none';
    }
    return TEXT_KINDS.has(field.fieldType) ? field.fieldType as OfficeControlKind : 'Text';
  }

  /** The placeholder of a Number: its decimals as the Danish keyboard writes them ("0,0" for one). */
  numberPlaceholder(field: OfficeRegistrationFieldModel): string {
    return field.decimals ? `0,${'0'.repeat(field.decimals)}` : '0';
  }

  numberInvalid(field: OfficeRegistrationFieldModel): boolean {
    const value = this.answers[field.fieldId].text.trim();
    return this.controlKind(field) === 'Number' && value !== '' && !isOfficeNumber(value);
  }

  toggleOption(answer: AnswerState, key: string): void {
    if (!answer.selected.delete(key)) {
      answer.selected.add(key);
    }
  }

  register(): void {
    const form = this.form;
    if (!form || this.siteId == null || !this.canRegister) {
      return;
    }
    this.saving = true;
    this.error = null;
    let answered = false;
    this.service.register(this.data.complianceId, {
      siteId: this.siteId,
      doneDate: this.doneDate,
      note: this.note.trim() || null,
      answers: form.fields.map(field => this.answerOf(field)),
    }).pipe(finalize(() => (this.saving = false))).subscribe({
      next: result => {
        answered = true;
        if (result?.success) {
          this.dialogRef.close(result.model);
        } else {
          this.fail(result, COMPLIANCE_GENERIC_ERROR);
        }
      },
      error: e => {
        answered = true;
        this.fail(e, COMPLIANCE_GENERIC_ERROR);
      },
      complete: () => {
        if (!answered) {
          this.error = COMPLIANCE_GENERIC_ERROR;
        }
      },
    });
  }

  cancel(): void {
    this.dialogRef.close();
  }

  /** The server's reason for a refused call, else the given generic key. */
  private fail(error: unknown, fallback: string): void {
    this.error = complianceErrorMessage(error) ?? fallback;
  }

  private fieldValid(field: OfficeRegistrationFieldModel): boolean {
    const answer = this.answers[field.fieldId];
    if (answer.deviation && !answer.deviationNote.trim()) {
      return false;
    }
    if (!field.officeCanFill) {
      return true;
    }
    if (this.numberInvalid(field)) {
      return false;
    }
    if (!field.required) {
      return true;
    }
    return this.controlKind(field) === 'CheckBox' ? answer.checked : this.valueOf(field) != null;
  }

  /**
   * A field's value as the app stores it, or null when nothing is answered: CheckBox "checked" or "unchecked",
   * MultiSelect the keys joined by "|" in the options' order, the rest the trimmed text.
   */
  private valueOf(field: OfficeRegistrationFieldModel): string | null {
    const answer = this.answers[field.fieldId];
    switch (this.controlKind(field)) {
      case 'Picture':
      case 'none':
        return null;
      case 'CheckBox':
        return answer.checked ? 'checked' : 'unchecked';
      case 'MultiSelect':
        return field.options.filter(o => answer.selected.has(o.key)).map(o => o.key).join('|') || null;
      default:
        return answer.text.trim() || null;
    }
  }

  private answerOf(field: OfficeRegistrationFieldModel): OfficeRegistrationAnswerModel {
    const answer = this.answers[field.fieldId];
    return {
      fieldId: field.fieldId,
      value: this.valueOf(field),
      deviation: answer.deviation,
      deviationNote: answer.deviation ? answer.deviationNote.trim() : null,
    };
  }
}

/** The form's default worker while still one of its workers, else none. */
function defaultWorker(form: OfficeRegistrationFormModel): number | null {
  return form.workers.some(w => w.siteId === form.defaultWorkerSiteId) ? form.defaultWorkerSiteId : null;
}
