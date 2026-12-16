import {describe, it, expect, beforeEach} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {NotificationLogSummaryModel} from '../../../../models';
import {CHART_MIN_LABEL_PX} from '../../notifications.helpers';
import {NotificationsSummaryComponent} from './notifications-summary.component';

const summary = (patch: Partial<NotificationLogSummaryModel> = {}): NotificationLogSummaryModel => ({
  sentToday: 0, sentLast7Days: 0, acceptedInRange: 0, failedInRange: 0, expiredInRange: 0, decidedInRange: 0,
  acceptedRate: null, failedToday: 0, pendingNow: 0,
  days: [{day: '2026-12-08', sent: 1, failed: 0, expired: 0}, {day: '2026-12-09', sent: 2, failed: 1, expired: 0}],
  ...patch,
});

describe('NotificationsSummaryComponent (DOM)', () => {
  let fixture: ComponentFixture<NotificationsSummaryComponent>;
  let el: HTMLElement;

  const render = (model: NotificationLogSummaryModel) => {
    fixture.componentRef.setInput('summary', model);
    fixture.detectChanges();
  };

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [TranslateModule.forRoot(), NotificationsSummaryComponent]});
    fixture = TestBed.createComponent(NotificationsSummaryComponent);
    el = fixture.nativeElement;
  });

  it('uses the warning colour on the queue tile only when something is waiting', () => {
    render(summary({pendingNow: 0}));
    expect(el.querySelector('#notificationsKpiQueue')!.classList).not.toContain('ns-queue');

    render(summary({pendingNow: 3}));
    expect(el.querySelector('#notificationsKpiQueue')!.classList).toContain('ns-queue');
  });

  it('grows the label size in viewBox units when the chart is drawn narrow, so labels stay readable', () => {
    render(summary());
    const svg = () => el.querySelector('#notificationsChart')!;
    expect(svg().getAttribute('font-size')).toBe(String(CHART_MIN_LABEL_PX));

    fixture.componentInstance.onChartWidth(280);
    expect(Number(svg().getAttribute('font-size'))).toBeCloseTo(22);

    fixture.componentInstance.onChartWidth(1000);
    expect(svg().getAttribute('font-size')).toBe(String(CHART_MIN_LABEL_PX));
  });
});
