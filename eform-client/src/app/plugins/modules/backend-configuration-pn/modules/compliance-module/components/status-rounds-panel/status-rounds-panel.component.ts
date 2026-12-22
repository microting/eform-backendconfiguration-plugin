import {Component, EventEmitter, Input, Output} from '@angular/core';
import {RouterLink} from '@angular/router';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {formatStartDate} from '../../models/compliance-planning.models';
import {ADHOC_TASKS_URL, ControlRoundsModel} from '../../models/compliance-status.models';

/**
 * The Status tab's side panel: one control's sub-controls ("Delkontroller") and its rounds ("Udførelser") in the
 * period, newest first, each with its date, chip, the worker's initials, "reg. af kontoret", "påmindelse <dato>" and
 * its deviations with "Åbn i Adhoc". The red "Ikke udført" chip is a button only on a round the server lets the office
 * register (`canRegister`); it emits `register` with the round's compliance id ("Udfør fra kontoret"). A round whose
 * follow-ups are still owed (`followUpsPending`: a round the office registered, or a done round with an app rule's
 * follow-up owed) has "Opret opfølgninger igen", which emits `retryFollowUps`; it is disabled while `retryingId` is that
 * round.
 */
@Component({
  selector: 'app-compliance-status-rounds-panel',
  imports: [RouterLink, MatIcon, TranslatePipe],
  templateUrl: './status-rounds-panel.component.html',
})
export class ComplianceStatusRoundsPanelComponent {
  @Input({required: true}) rounds!: ControlRoundsModel;
  /** The round whose follow-ups are being made again, if any. */
  @Input() retryingId: number | null = null;
  /** The compliance id of the round to register from the office. */
  @Output() register = new EventEmitter<number>();
  /** The compliance id of the round whose follow-ups to make again. */
  @Output() retryFollowUps = new EventEmitter<number>();
  @Output() closed = new EventEmitter<void>();

  readonly adhocUrl = ADHOC_TASKS_URL;
  readonly formatDate = formatStartDate;
}
