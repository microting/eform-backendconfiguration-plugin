import {
  Component,
  EventEmitter,
  Input,
  OnChanges,
  OnDestroy,
  Output,
  SimpleChanges,
  inject,
} from '@angular/core';
import {FormControl, ReactiveFormsModule, Validators} from '@angular/forms';
import {MatChip} from '@angular/material/chips';
import {MatFormField, MatLabel} from '@angular/material/form-field';
import {MatIcon} from '@angular/material/icon';
import {MatInput} from '@angular/material/input';
import {TranslatePipe} from '@ngx-translate/core';
import {Subscription, interval} from 'rxjs';
import {finalize, take} from 'rxjs/operators';
import {
  BackendConfigurationPnContactVerificationService,
  ContactChannel,
} from '../../../../services';
import {
  ContactCopy,
  ContactMessage,
  DEFAULT_RESEND_SECONDS,
  contactRefusalMessage,
} from './contact-message';

/**
 * Edit worker: the admin confirms the worker's phone (SMS code) or e-mail (code from the mail).
 * The worker reads the code aloud, the admin types it. One instance per channel, placed under its
 * field. The parent owns what is confirmed: it passes `confirmed` in and is told the confirmed
 * target through `confirmedTarget`, so editing the field afterwards clears the mark there.
 *
 * The code goes to the field's current value (ruling R7: sending stores nothing; the portal stores
 * the number on confirm and mirrors it back). Changing the field drops a pending code.
 */
@Component({
  selector: 'app-worker-contact-verification',
  imports: [ReactiveFormsModule, TranslatePipe, MatChip, MatFormField, MatLabel, MatIcon, MatInput],
  templateUrl: './worker-contact-verification.component.html',
  styleUrls: ['./worker-contact-verification.component.scss'],
})
export class WorkerContactVerificationComponent implements OnChanges, OnDestroy {
  private contactService = inject(BackendConfigurationPnContactVerificationService);

  readonly copy = ContactCopy;

  @Input({required: true}) channel: ContactChannel = 'sms';
  /** Names the worker's login user to the host: its saved e-mail, or its number (see `contactKey`). */
  @Input({required: true}) contactKey = '';
  /** The field's current value: the phone number or the e-mail. */
  @Input() target = '';
  /** False while the field's own validator refuses the value. */
  @Input() targetValid = true;
  /** The field's current value is confirmed. */
  @Input() confirmed = false;
  /** E-mail only: the field differs from the saved e-mail, which is the only one the portal confirms. */
  @Input() needsSave = false;
  /** The status says a code is open for the saved value: "Send again" and the code field at once (ruling 8). */
  @Input() pending = false;
  /** The worker has no my.microting.com link: the hint stands in place of the buttons (ruling 9). */
  @Input() notLinked = false;
  /** Emits the target that was just confirmed. */
  @Output() confirmedTarget = new EventEmitter<string>();

  /** The target the open code was sent to; null when no code is open. */
  codeSentTo: string | null = null;
  resendIn = 0;
  busy = false;
  message: ContactMessage | null = null;
  readonly code = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, Validators.pattern(/^\d{6}$/)],
  });

  private countdown$?: Subscription;
  private request$?: Subscription;

  get trimmedTarget(): string {
    return (this.target ?? '').trim();
  }

  get canSend(): boolean {
    return !this.busy && !this.needsSave && this.targetValid && this.trimmedTarget.length > 0 && this.resendIn === 0;
  }

  /** "Send again" while a code is open; otherwise "Send code" / "Send confirmation". */
  get sendLabel(): string {
    if (this.codeSentTo !== null) {
      return ContactCopy.SendAgain;
    }
    return this.channel === 'sms' ? ContactCopy.SendCode : ContactCopy.SendConfirmation;
  }

  get codeLabel(): string {
    return this.channel === 'sms' ? ContactCopy.CodeFromSms : ContactCopy.CodeFromEmail;
  }

  ngOnChanges(changes: SimpleChanges): void {
    // An open code, a wait and a refusal all belong to the target they came from: a new value starts over.
    const change = changes['target'];
    if (change && !change.firstChange && (change.previousValue ?? '').trim() !== this.trimmedTarget) {
      this.resetFlow();
    }
    // The open code the status reports was sent to the saved value, which the field holds when the dialog opens
    // (an e-mail block created for an unsaved address has none).
    if (changes['pending']?.firstChange && this.pending && !this.confirmed && !this.needsSave
      && this.codeSentTo === null && this.trimmedTarget.length > 0) {
      this.codeSentTo = this.trimmedTarget;
    }
  }

  send(): void {
    if (!this.canSend) {
      return;
    }
    const target = this.trimmedTarget;
    this.busy = true;
    this.message = null;
    this.request$?.unsubscribe();
    this.request$ = this.contactService.sendCode(this.contactKey, this.channel, target)
      .pipe(finalize(() => this.busy = false))
      .subscribe({
        next: (result) => {
          if (result?.success) {
            this.codeSentTo = target;
            this.code.reset();
            this.startCountdown(result.model?.resendInSeconds ?? DEFAULT_RESEND_SECONDS);
            return;
          }
          this.message = contactRefusalMessage(result?.message, result?.model);
          if (result?.message === 'ContactTooSoon') {
            this.startCountdown(result.model?.resendInSeconds ?? DEFAULT_RESEND_SECONDS);
          }
        },
        error: () => {
          this.message = contactRefusalMessage(null);
        },
      });
  }

  confirm(): void {
    if (this.busy || this.codeSentTo === null || this.code.invalid) {
      return;
    }
    const target = this.codeSentTo;
    this.busy = true;
    this.message = null;
    this.request$?.unsubscribe();
    this.request$ = this.contactService.confirm(this.contactKey, this.channel, target, this.code.value)
      .pipe(finalize(() => this.busy = false))
      .subscribe({
        next: (result) => {
          if (result?.success && result.model?.confirmed) {
            this.resetFlow();
            this.confirmedTarget.emit(target);
            return;
          }
          this.message = contactRefusalMessage(result?.message, result?.model);
        },
        error: () => {
          this.message = contactRefusalMessage(null);
        },
      });
  }

  ngOnDestroy(): void {
    this.countdown$?.unsubscribe();
    this.request$?.unsubscribe();
  }

  private startCountdown(seconds: number): void {
    this.countdown$?.unsubscribe();
    this.resendIn = Math.max(0, Math.ceil(seconds));
    if (this.resendIn === 0) {
      return;
    }
    this.countdown$ = interval(1000).pipe(take(this.resendIn)).subscribe(() => this.resendIn--);
  }

  private resetFlow(): void {
    this.codeSentTo = null;
    this.code.reset();
    this.countdown$?.unsubscribe();
    this.resendIn = 0;
    this.message = null;
  }
}
