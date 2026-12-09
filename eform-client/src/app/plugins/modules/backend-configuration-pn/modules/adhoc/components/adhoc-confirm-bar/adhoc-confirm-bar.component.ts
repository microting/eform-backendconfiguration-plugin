import {AfterViewInit, Component, ElementRef, EventEmitter, Input, Output} from '@angular/core';

/**
 * An inline confirm inside the side panel ("Kassér ændringer?", "Slet opgaven?"): the text, then Cancel and the
 * confirm action. Texts arrive translated. It takes focus when it appears, so the keyboard lands on the question.
 */
@Component({
  selector: 'app-adhoc-confirm-bar',
  template: `
    <div class="alert adhoc-confirm-bar" role="alertdialog" tabindex="-1"
         [class.alert--warning]="kind === 'warning'" [class.alert--error]="kind === 'error'"
         [attr.id]="barId" [attr.aria-label]="question || text">
      <span class="adhoc-confirm-bar__text">
        <span [attr.id]="textId">{{ text }}</span>
        @if (question) {
          <strong> {{ question }}</strong>
        }
      </span>
      <span class="adhoc-confirm-bar__actions">
        <button type="button" class="btn-cancel" [attr.id]="cancelId" (click)="cancel.emit()">{{ cancelLabel }}</button>
        <button type="button" class="btn-delete" [attr.id]="confirmId" (click)="confirm.emit()">{{ confirmLabel }}</button>
      </span>
    </div>
  `,
})
export class AdhocConfirmBarComponent implements AfterViewInit {
  @Input() kind: 'warning' | 'error' = 'warning';
  @Input() text = '';
  @Input() question = '';
  @Input() confirmLabel = '';
  @Input() cancelLabel = '';
  @Input() barId?: string;
  @Input() textId?: string;
  @Input() cancelId?: string;
  @Input() confirmId?: string;
  @Output() confirm = new EventEmitter<void>();
  @Output() cancel = new EventEmitter<void>();

  constructor(private host: ElementRef<HTMLElement>) {}

  ngAfterViewInit(): void {
    this.host.nativeElement.querySelector<HTMLElement>('[role="alertdialog"]')?.focus();
  }
}
