import {describe, it, expect, afterEach} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocKpisModel} from '../../../../models';
import {AdhocKpiState, AdhocKpiTilesComponent} from './adhoc-kpi-tiles.component';

describe('AdhocKpiTilesComponent', () => {
  let fixture: ComponentFixture<AdhocKpiTilesComponent>;

  const kpis: AdhocKpisModel = {
    open: 7, urgentOpen: 3, overdueOpen: 2, doneInPeriod: 12, doneLast7Days: 5,
    onTimeRate: [
      {isoYear: 2026, isoWeek: 48, doneWithDeadline: 0, doneOnTime: 0},
      {isoYear: 2026, isoWeek: 49, doneWithDeadline: 7, doneOnTime: 6},
    ],
    moduleStatus: 'requiresAction',
  };
  const empty: AdhocKpisModel = {
    open: 0, urgentOpen: 0, overdueOpen: 0, doneInPeriod: 0, doneLast7Days: 0, onTimeRate: [], moduleStatus: 'ok',
  };

  const el = (selector: string): HTMLElement => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => el(selector)?.textContent.trim();
  const values = (): string[] =>
    Array.from(fixture.nativeElement.querySelectorAll('.adhoc-kpi .kpi-card__value') as NodeListOf<HTMLElement>)
      .map(v => v.textContent.trim());

  function render(model: AdhocKpisModel | null, state: AdhocKpiState): void {
    TestBed.configureTestingModule({imports: [AdhocKpiTilesComponent, TranslateModule.forRoot()]});
    fixture = TestBed.createComponent(AdhocKpiTilesComponent);
    fixture.componentRef.setInput('kpis', model);
    fixture.componentRef.setInput('state', state);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  it('ready: values, alert modifiers, D2 and chip', () => {
    render(kpis, 'ready');
    expect(values()).toEqual(['7', '2', '3', '5', '85 %']);
    expect(text('#adhocKpi-open .kpi-card__value')).toBe('7');
    expect(text('#adhocKpi-overdue .kpi-card__value')).toBe('2');
    expect(text('#adhocKpi-urgent .kpi-card__value')).toBe('3');
    expect(text('#adhocKpi-done7 .kpi-card__value')).toBe('5');
    expect(text('#adhocKpi-onTime .kpi-card__value')).toBe('85 %');
    expect(text('#adhocKpi-onTime .kpi-card__hint')).toBe('AdhocKpiOnTimeHint');
    expect(el('#adhocKpi-onTime').classList).toContain('adhoc-kpi--on-target');
    expect(el('#adhocKpi-onTime').classList).not.toContain('adhoc-kpi--below-target');
    expect(el('#adhocKpi-overdue').classList).toContain('adhoc-kpi--alert');
    expect(el('#adhocKpi-urgent').classList).toContain('adhoc-kpi--alert');
    expect(el('#adhocKpi-open').classList).not.toContain('adhoc-kpi--alert');
    expect(el('#adhocKpi-open #adhocKpiStatus').classList).toContain('status-chip');
    expect(el('#adhocKpiStatus').classList).toContain('status-chip--inaktiv');
    expect(text('#adhocKpiStatus')).toBe('AdhocKpiStatusRequiresAction');
    expect(el('#adhocKpis').getAttribute('role')).toBe('region');
    expect(el('#adhocKpis').getAttribute('aria-label')).toBe('AdhocKpiRegion');
    expect(el('#adhocKpis').getAttribute('aria-busy')).toBe('false');
  });

  it('below target is amber; 0 overdue is not red', () => {
    render({
      ...kpis,
      overdueOpen: 0,
      onTimeRate: [{isoYear: 2026, isoWeek: 48, doneWithDeadline: 13, doneOnTime: 11}],
    }, 'ready');
    expect(text('#adhocKpi-onTime .kpi-card__value')).toBe('84 %');
    expect(el('#adhocKpi-onTime').classList).toContain('adhoc-kpi--below-target');
    expect(el('#adhocKpi-onTime').classList).not.toContain('adhoc-kpi--on-target');
    expect(el('#adhocKpi-overdue').classList).not.toContain('adhoc-kpi--alert');
  });

  it('empty: zeros, D2 dash with none-hint, chip ok', () => {
    render(empty, 'ready');
    expect(values()).toEqual(['0', '0', '0', '0', '–']);
    expect(text('#adhocKpi-onTime .kpi-card__hint')).toBe('AdhocKpiOnTimeNone');
    expect(el('#adhocKpi-onTime').classList).not.toContain('adhoc-kpi--on-target');
    expect(el('#adhocKpi-onTime').classList).not.toContain('adhoc-kpi--below-target');
    expect(el('#adhocKpiStatus').classList).toContain('status-chip--aktiv');
    expect(text('#adhocKpiStatus')).toBe('AdhocKpiStatusOk');
    expect(el('#adhocKpi-urgent').classList).not.toContain('adhoc-kpi--alert');
  });

  it('followUp maps to status-chip--afventer', () => {
    render({...kpis, moduleStatus: 'followUp'}, 'ready');
    expect(el('#adhocKpiStatus').classList).toContain('status-chip--afventer');
    expect(text('#adhocKpiStatus')).toBe('AdhocKpiStatusFollowUp');
  });

  it('loading: every value is a dash and aria-busy is true', () => {
    render(null, 'loading');
    expect(values()).toEqual(['–', '–', '–', '–', '–']);
    expect(el('#adhocKpis').getAttribute('aria-busy')).toBe('true');
    expect(el('#adhocKpiStatus')).toBeNull();
    expect(el('#adhocKpi-onTime .kpi-card__hint')).toBeNull();
  });

  it('reload keeps the old numbers: state loading with kpis set shows the numbers', () => {
    render(kpis, 'loading');
    expect(text('#adhocKpi-open .kpi-card__value')).toBe('7');
    expect(el('#adhocKpis').getAttribute('aria-busy')).toBe('true');
  });

  it('four-digit counts stay plain integers', () => {
    render({...kpis, open: 1234}, 'ready');
    expect(text('#adhocKpi-open .kpi-card__value')).toBe('1234');
  });

  it('error: one helper line, no tiles', () => {
    render(kpis, 'error');
    expect(text('#adhocKpisUnavailable')).toBe('AdhocKpiUnavailable');
    expect(el('#adhocKpisUnavailable').classList).toContain('helper-text');
    expect(fixture.nativeElement.querySelectorAll('.adhoc-kpi').length).toBe(0);
    expect(el('#adhocKpisNoScope')).toBeNull();
  });

  it('noScope: one neutral line, no tiles, no error line', () => {
    render(null, 'noScope');
    expect(text('#adhocKpisNoScope')).toBe('AdhocKpiNoScope');
    expect(el('#adhocKpisNoScope').classList).toContain('helper-text');
    expect(fixture.nativeElement.querySelectorAll('.adhoc-kpi').length).toBe(0);
    expect(el('#adhocKpisUnavailable')).toBeNull();
  });
});
