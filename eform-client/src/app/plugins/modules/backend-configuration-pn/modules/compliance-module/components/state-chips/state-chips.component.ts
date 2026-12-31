import {Component, input} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';

/**
 * The running / paused (and, when given, not started) chips of Planlægning: the setups list ("compact": the running
 * count alone, "0" for none), a property's card and the property page's head.
 */
@Component({
  selector: 'app-compliance-state-chips',
  imports: [TranslatePipe],
  template: `
    @if (running()) {
      <span class="badge badge-success" data-state="running" [attr.id]="idOf('Running')">{{
        compact() ? running() : ('Compliance setups: {{n}} running' | translate: {n: running()}) }}</span>
    } @else if (compact()) {
      0
    }
    @if (paused()) {
      <span class="badge badge-warning" data-state="paused" [attr.id]="idOf('Paused')">{{
        'Compliance setups: {{n}} paused' | translate: {n: paused()} }}</span>
    }
    @if (notStarted() > 0) {
      <span class="badge badge-neutral" data-state="not-started" [attr.id]="idOf('NotStarted')">{{
        'Compliance setups: {{n}} not started' | translate: {n: notStarted()} }}</span>
    }
  `,
})
export class ComplianceStateChipsComponent {
  readonly running = input(0);
  readonly paused = input(0);
  readonly notStarted = input(0);
  readonly compact = input(false);
  /** Ids of the chips: `<idPrefix>Running`, `Paused`, `NotStarted`. */
  readonly idPrefix = input<string | null>(null);

  idOf(kind: string): string | null {
    const prefix = this.idPrefix();
    return prefix ? prefix + kind : null;
  }
}
