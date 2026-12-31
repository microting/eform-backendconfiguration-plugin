import {Component, inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogClose, MatDialogContent, MatDialogTitle} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';

/** One translated piece of a line: its key and the values for it. */
export interface ComplianceConfirmPart {
  key: string;
  params?: Record<string, unknown>;
}

/** A line of the dialog: the pieces read after each other; `helper` lines are the small print. */
export interface ComplianceConfirmLine {
  parts: ComplianceConfirmPart[];
  helper?: boolean;
}

export interface ComplianceConfirmDialogData {
  /** The ids of the dialog's elements: `<idPrefix>Confirm`, `<idPrefix>CancelBtn` and `<idPrefix>ConfirmBtn`. */
  idPrefix: string;
  title: ComplianceConfirmPart;
  lines: ComplianceConfirmLine[];
  /** The confirm button: a Material Symbols name and a translation key. */
  confirmIcon: string;
  confirmLabel: string;
}

/**
 * A question with "Annullér" and one red confirm button, as Skallen's `.dlg` ("Nulstil kørsel af …?", "Slet …?"). It
 * closes with true on the confirm button and with undefined on Annullér, Escape and the backdrop.
 */
@Component({
  selector: 'app-compliance-confirm-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, MatDialogClose, MatIcon, TranslatePipe],
  templateUrl: './confirm-dialog.component.html',
})
export class ComplianceConfirmDialogComponent {
  readonly data = inject<ComplianceConfirmDialogData>(MAT_DIALOG_DATA);
}
