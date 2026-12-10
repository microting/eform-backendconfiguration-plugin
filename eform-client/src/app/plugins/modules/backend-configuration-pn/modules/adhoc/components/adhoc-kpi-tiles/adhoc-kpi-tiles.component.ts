import {Component, Input, OnChanges} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';
import {AdhocKpisModel, AdhocModuleStatus} from '../../../../models';
import {ADHOC_KPI_TARGET, AdhocOnTimeView, adhocOnTime} from '../../adhoc-kpi.util';

/**
 * loading: the first answer has not arrived (a reload keeps the previous numbers); error: the call failed;
 * noScope: the server refused the KPIs for the chosen property (the caller is not a leader there).
 */
export type AdhocKpiState = 'loading' | 'ready' | 'error' | 'noScope';

/** D3 (U6): the chip modifier and text per module status. */
const STATUS_CHIPS: Record<AdhocModuleStatus, {modifier: string; labelKey: string}> = {
  requiresAction: {modifier: 'status-chip--inaktiv', labelKey: 'AdhocKpiStatusRequiresAction'},
  followUp: {modifier: 'status-chip--afventer', labelKey: 'AdhocKpiStatusFollowUp'},
  ok: {modifier: 'status-chip--aktiv', labelKey: 'AdhocKpiStatusOk'},
};

const NO_VALUE = '–';

/**
 * The KPI row at the top of the Adhoc list (spec §16/§18, WS-U U1-U7): Åbne opgaver with the D3 status chip,
 * Overskredne, Haster, Udført de sidste 7 dage and D2 Løst inden for fristen. Presentational: the container fetches.
 * Styled in eform-angular-frontend `_adhoc.scss` (WS-U section) for both themes.
 */
@Component({
  selector: 'app-adhoc-kpi-tiles',
  imports: [TranslatePipe],
  templateUrl: './adhoc-kpi-tiles.component.html',
})
export class AdhocKpiTilesComponent implements OnChanges {
  @Input() kpis: AdhocKpisModel | null = null;
  @Input() state: AdhocKpiState = 'loading';

  readonly target = ADHOC_KPI_TARGET;
  onTime: AdhocOnTimeView = adhocOnTime(null);

  ngOnChanges(): void {
    this.onTime = adhocOnTime(this.kpis?.onTimeRate);
  }

  get chip(): {modifier: string; labelKey: string} | null {
    return this.kpis ? STATUS_CHIPS[this.kpis.moduleStatus] ?? null : null;
  }

  /** A count as a plain integer ("1234", no grouping), or a dash before the first answer. */
  count(value: number | undefined): string {
    return this.kpis && value != null ? String(value) : NO_VALUE;
  }

  get onTimeValue(): string {
    return this.kpis && this.onTime.percent != null ? `${this.onTime.percent} %` : NO_VALUE;
  }

  /** Overskredne and Haster turn red only above zero (U6). */
  alert(value: number | undefined): boolean {
    return !!this.kpis && (value ?? 0) > 0;
  }
}
