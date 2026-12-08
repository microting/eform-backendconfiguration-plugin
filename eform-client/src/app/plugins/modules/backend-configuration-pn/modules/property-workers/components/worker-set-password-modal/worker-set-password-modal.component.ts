import {Component} from '@angular/core';
import {CdkScrollable} from '@angular/cdk/scrolling';
import {NgIf} from '@angular/common';
import {ReactiveFormsModule} from '@angular/forms';
import {MatDialogActions, MatDialogContent, MatDialogTitle} from '@angular/material/dialog';
import {MatError, MatFormField, MatLabel, MatSuffix} from '@angular/material/form-field';
import {MatIcon} from '@angular/material/icon';
import {MatInput} from '@angular/material/input';
import {MatPasswordStrengthModule} from '@angular-material-extensions/password-strength';
import {TranslatePipe} from '@ngx-translate/core';
import {UserSetPasswordComponent} from 'src/app/modules/account-management/components';

/** Dialog data: `email` names the login to the change-password call; `contact` is what the admin sees. */
export interface WorkerSetPasswordData {
  email: string;
  contact: string;
}

/**
 * The host's "Set password" dialog for a worker. The login is named by its key, which for a phone-only worker is
 * a synthetic address that must never be shown, so this template shows the worker's e-mail or phone instead.
 * Form, validation and the call are the host component's.
 */
@Component({
  selector: 'app-worker-set-password-modal',
  templateUrl: './worker-set-password-modal.component.html',
  imports: [
    MatDialogTitle,
    CdkScrollable,
    MatDialogContent,
    ReactiveFormsModule,
    MatFormField,
    MatLabel,
    MatInput,
    MatIcon,
    MatSuffix,
    NgIf,
    MatError,
    MatPasswordStrengthModule,
    MatDialogActions,
    TranslatePipe,
  ],
})
export class WorkerSetPasswordModalComponent extends UserSetPasswordComponent {
  get contact(): string {
    return (this.selectedUser as unknown as Partial<WorkerSetPasswordData>).contact ?? '';
  }

  get contactIsEmail(): boolean {
    return this.contact.includes('@');
  }
}
