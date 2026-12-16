import {Component, Input, OnChanges} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';
import {AdhocKpisModel, AdhocModuleStatus} from '../../../../models';
import {ADHOC_KPI_TARGET, adhocOnTime} from '../../adhoc-kpi.util';

/**
 * loading: the first answer has not arrived (a reload keeps the previous numbers); error: the call failed;
 * noScope: the server refused the KPIs for the chosen property (the caller is not a leader there).
 */
export type AdhocKpiState = 'loading' | 'ready' | 'error' | 'noScope';

interface AdhocKpiChip {
  modifier: string;
  labelKey: string;
}

/** D3 (U6): the chip modifier and text per module status. */
const STATUS_CHIPS: Record<AdhocModuleStatus, AdhocKpiChip> = {
  requiresAction: {modifier: 'status-chip--inaktiv', labelKey: 'AdhocKpiStatusRequiresAction'},
  followUp: {modifier: 'status-chip--afventer', labelKey: 'AdhocKpiStatusFollowUp'},
  ok: {modifier: 'status-chip--aktiv', labelKey: 'AdhocKpiStatusOk'},
};

const NO_VALUE = '–';

/** One count tile: `id` completes `#adhocKpi-<id>`; `alert` paints the value red (U6). */
interface AdhocKpiTile {
  id: 'open' | 'overdue' | 'urgent' | 'done7';
  labelKey: string;
  value: string;
  alert: boolean;
}

/** Everything the template shows, computed once per input change. */
interface AdhocKpiTilesView {
  tiles: AdhocKpiTile[];
  /** The D3 chip on Åbne opgaver; undefined before the first answer (or for a status this web does not know). */
  chip: AdhocKpiChip | undefined;
  onTimeText: string;
  /** The D2 hint; null before the first answer. */
  onTimeHint: {key: string; params?: {week: number; target: number}} | null;
  /** The D2 tile's border modifier ('' while there is no value). */
  accent: string;
}

/** A count as a plain integer ("1234", no grouping), or a dash before the first answer. */
const count = (kpis: AdhocKpisModel | null, value: number | undefined): string =>
  kpis && value != null ? String(value) : NO_VALUE;

function buildView(kpis: AdhocKpisModel | null): AdhocKpiTilesView {
  const onTime = adhocOnTime(kpis?.onTimeRate);
  const hasRate = !!kpis && onTime.percent != null;
  return {
    tiles: [
      {id: 'open', labelKey: 'AdhocKpiOpen', value: count(kpis, kpis?.open), alert: false},
      {id: 'overdue', labelKey: 'AdhocKpiOverdue', value: count(kpis, kpis?.overdueOpen), alert: (kpis?.overdueOpen ?? 0) > 0},
      {id: 'urgent', labelKey: 'AdhocKpiUrgent', value: count(kpis, kpis?.urgentOpen), alert: (kpis?.urgentOpen ?? 0) > 0},
      {id: 'done7', labelKey: 'AdhocKpiDone7', value: count(kpis, kpis?.doneLast7Days), alert: false},
    ],
    chip: kpis ? STATUS_CHIPS[kpis.moduleStatus] : undefined,
    onTimeText: hasRate ? `${onTime.percent} %` : NO_VALUE,
    onTimeHint: !kpis ? null
      : hasRate ? {key: 'AdhocKpiOnTimeHint', params: {week: onTime.isoWeek, target: ADHOC_KPI_TARGET}}
      : {key: 'AdhocKpiOnTimeNone'},
    accent: !hasRate ? '' : onTime.belowTarget ? 'adhoc-kpi--below-target' : 'adhoc-kpi--on-target',
  };
}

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

  view: AdhocKpiTilesView = buildView(null);

  ngOnChanges(): void {
    this.view = buildView(this.kpis);
  }
}
