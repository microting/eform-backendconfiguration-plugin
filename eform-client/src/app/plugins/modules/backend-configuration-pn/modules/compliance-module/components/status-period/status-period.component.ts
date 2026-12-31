import {Component, EventEmitter, Input, Output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {TranslatePipe} from '@ngx-translate/core';
import type {StatusPeriodPreset} from '../status-page/status-page.component';

/**
 * The Periode filter of the Status pages (the list of sets and a set's own page): År til dato, the two calendar
 * years or a free Fra/Til. It only shows and reports the choice; the page resolves it (`resolvePeriod`) and reads.
 */
@Component({
  selector: 'app-compliance-status-period',
  imports: [FormsModule, TranslatePipe],
  templateUrl: './status-period.component.html',
})
export class ComplianceStatusPeriodComponent {
  @Input({required: true}) preset!: StatusPeriodPreset;
  @Input() from = '';
  @Input() to = '';
  /** The year "Kalenderår" counts from: this one and the one before. */
  readonly year = new Date().getFullYear();
  @Output() presetChange = new EventEmitter<StatusPeriodPreset>();
  @Output() dateChange = new EventEmitter<{field: 'from' | 'to'; value: string}>();
}
