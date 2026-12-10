import {describe, it, expect} from 'vitest';
import {NotificationLogRowModel, NotificationLogWorkerModel, NotificationState} from '../../models';
import {
  CHART,
  CHART_MIN_LABEL_PX,
  buildTimeline,
  chartFontSize,
  chartLabelStep,
  chartModel,
  initials,
  niceMax,
  periodStartUtc,
  stateMeta,
  statesOf,
  stripTone,
  workerHealth,
} from './notifications.helpers';

const now = new Date('2026-12-09T12:00:00Z');

function row(patch: Partial<NotificationLogRowModel>): NotificationLogRowModel {
  return {
    id: 1, title: 'Vask foderkrybber', body: 'Starter kl. 07:00', sdkSiteId: 3, workerName: 'Mette',
    propertyId: 1, propertyName: 'Grønhøj', createdAtUtc: '2026-12-08T10:00:00Z', sendAtUtc: '2026-12-09T05:45:00Z',
    plannedStartUtc: '2026-12-09T06:00:00Z', sentAtUtc: null, withdrawnAtUtc: null, state: NotificationState.Pending,
    attempts: 0, lastError: null, updatedAtUtc: '2026-12-08T10:00:00Z', ...patch,
  };
}

describe('notification dashboard helpers', () => {
  it('periodStartUtc gives local midnight so the period holds whole local days, today included', () => {
    const start = new Date(periodStartUtc(14, now));
    expect([start.getFullYear(), start.getMonth(), start.getDate(), start.getHours(), start.getMinutes()])
      .toEqual([2026, 10, 26, 0, 0]);
    expect(new Date(periodStartUtc(1, now)).getDate()).toBe(new Date(now).getDate());
  });

  it('says "Accepted by Firebase", never "Delivered"', () => {
    expect(stateMeta(NotificationState.Sent).label).toBe('Accepted by Firebase');
    expect(Object.values(NotificationState).filter((s) => typeof s === 'number')
      .map((s) => stateMeta(s as NotificationState).label)).not.toContain('Delivered');
  });

  it('statesOf maps the filter keys to states; "withdrawn" covers the three withdraw states', () => {
    expect(statesOf(['failed', 'withdrawn'])).toEqual([
      NotificationState.WithdrawPending, NotificationState.Withdrawing, NotificationState.Withdrawn,
      NotificationState.Failed,
    ]);
    expect(statesOf([])).toEqual([]);
  });

  describe('buildTimeline', () => {
    it('a sent and withdrawn reminder: planned, due, accepted, task start, withdrawn — in time order', () => {
      const t = buildTimeline(row({
        state: NotificationState.Withdrawn, sentAtUtc: '2026-12-09T05:45:03Z', withdrawnAtUtc: '2026-12-09T09:00:00Z',
      }), now);
      expect(t.map((e) => e.label)).toEqual([
        'Planned', 'Due to be sent', 'Accepted by Firebase', 'Task starts', 'Withdrawn from the phone',
      ]);
      expect(t.every((e) => e.tone === '')).toBe(true);
    });

    it('a failed reminder carries the attempts and the error code', () => {
      const t = buildTimeline(row({
        state: NotificationState.Failed, attempts: 5, lastError: 'CREDENTIAL_MISSING', updatedAtUtc: '2026-12-09T05:50:00Z',
      }), now);
      const failed = t.find((e) => e.tone === 'err')!;
      expect(failed.label).toBe('Failed after {{attempts}} attempts');
      expect(failed.params).toEqual({attempts: 5});
      expect(failed.code).toBe('CREDENTIAL_MISSING');
    });

    it('a Failed row that was sent is a failed withdraw', () => {
      const t = buildTimeline(row({state: NotificationState.Failed, sentAtUtc: '2026-12-09T05:45:03Z'}), now);
      expect(t.map((e) => e.label)).toContain('Withdraw failed');
      expect(t.map((e) => e.label)).toContain('Accepted by Firebase');
    });

    it('an overdue pending reminder is "waiting in the queue"; a future one is marked as future', () => {
      expect(buildTimeline(row({}), now).map((e) => e.label)).toContain('Waiting in the queue');
      const future = buildTimeline(row({
        sendAtUtc: '2026-12-09T13:45:00Z', plannedStartUtc: '2026-12-09T14:00:00Z',
      }), now);
      expect(future.map((e) => e.label)).not.toContain('Waiting in the queue');
      expect(future.filter((e) => e.tone === 'future').map((e) => e.label)).toEqual(['Due to be sent', 'Task starts']);
    });

    it('expired and cancelled rows say how they ended', () => {
      expect(buildTimeline(row({state: NotificationState.Expired}), now).find((e) => e.tone === 'warn')?.label)
        .toBe('Expired – not sent before the task started');
      expect(buildTimeline(row({state: NotificationState.Cancelled}), now).map((e) => e.label))
        .toContain('Cancelled before sending');
    });
  });

  describe('chart', () => {
    it('niceMax rounds up to four 1/2/5 steps', () => {
      expect(niceMax(0)).toBe(4);
      expect(niceMax(61)).toBe(80);
      expect(niceMax(9)).toBe(20);
      expect(niceMax(130)).toBe(200);
    });

    it('stacks accepted, failed and expired from the base line', () => {
      const m = chartModel([
        {day: '2026-12-08', sent: 40, failed: 20, expired: 0},
        {day: '2026-12-09', sent: 0, failed: 0, expired: 10},
      ]);
      expect(m.max).toBe(80);
      const [a, b] = m.bars;
      expect(a.sent.y + a.sent.h).toBe(CHART.base);
      expect(a.failed.y + a.failed.h).toBe(a.sent.y);
      expect(a.sent.h).toBeCloseTo(70);
      expect(b.expired.h).toBeCloseTo(17.5);
      expect(b.sent.h).toBe(0);
      expect(m.ticks.map((t) => t.value)).toEqual([0, 20, 40, 60, 80]);
      expect(b.showLabel).toBe(true);
      expect(b.key).toBe('2026-12-09');
    });

    it('keeps the labels at least 11 CSS px however narrow the chart is drawn, never smaller when wide', () => {
      expect(chartFontSize(300) * 300 / CHART.width).toBeCloseTo(CHART_MIN_LABEL_PX);
      expect(chartFontSize(CHART.width)).toBe(CHART_MIN_LABEL_PX);
      expect(chartFontSize(900)).toBe(CHART_MIN_LABEL_PX);
      expect(chartFontSize(0)).toBe(CHART_MIN_LABEL_PX);
    });

    it('labels every second day at the default size and fewer when the labels grow; the last day always', () => {
      expect(chartLabelStep(0, CHART_MIN_LABEL_PX)).toBe(2);
      expect(chartLabelStep(14, CHART_MIN_LABEL_PX)).toBe(2);
      expect(chartLabelStep(30, CHART_MIN_LABEL_PX)).toBe(2);
      expect(chartLabelStep(30, chartFontSize(300))).toBe(4);
      const days = Array.from({length: 30}, (_, i) => ({day: `d${i}`, sent: 0, failed: 0, expired: 0}));
      const labelled = chartModel(days, chartFontSize(300)).bars.filter((b) => b.showLabel).map((b) => b.key);
      expect(labelled.at(-1)).toBe('d29');
      expect(labelled).toHaveLength(8);
    });
  });

  describe('workers', () => {
    const day = (patch = {}) => ({day: '2026-12-09', sent: 0, failed: 0, expired: 0, pending: 0, ...patch});
    const worker = (days: any[], devices = 1): NotificationLogWorkerModel => ({
      sdkSiteId: 1, workerName: 'Mette Kjær Jensen', days,
      devices: Array.from({length: devices}, () => ({
        platform: 'android', deviceModel: 'SM-S901B', osVersion: '14', appVersion: '3.18.2', lastSeenAt: null,
        taskReminders: true, appBadge: false, hasPushToken: true,
      })),
    });

    it('stripTone: failure first, then waiting/expired, then accepted, else nothing', () => {
      expect(stripTone(day({sent: 3, failed: 1}))).toBe('err');
      expect(stripTone(day({sent: 3, expired: 1}))).toBe('warn');
      expect(stripTone(day({pending: 1}))).toBe('warn');
      expect(stripTone(day({sent: 1}))).toBe('ok');
      expect(stripTone(day())).toBe('none');
    });

    it('workerHealth', () => {
      expect(workerHealth(worker([day({failed: 1})]))).toBe('failed');
      expect(workerHealth(worker([day({expired: 1})]))).toBe('queued');
      expect(workerHealth(worker([day({sent: 1})], 0))).toBe('noDevice');
      expect(workerHealth(worker([day({sent: 1})]))).toBe('ok');
    });

    it('initials', () => {
      expect(initials('Mette Kjær Jensen')).toBe('MK');
      expect(initials(null)).toBe('?');
    });
  });
});
