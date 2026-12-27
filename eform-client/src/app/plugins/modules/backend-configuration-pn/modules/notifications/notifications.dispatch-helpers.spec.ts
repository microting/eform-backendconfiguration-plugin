import {describe, it, expect} from 'vitest';
import {
  NotificationDispatchKind,
  NotificationDispatchOutcome,
  NotificationLogDispatchModel,
  NotificationLogRowModel,
  NotificationState,
} from '../../models';
import {buildTimeline, deviceCountKey, deviceName, dispatchTimeline, reminderSend, rowDevices} from './notifications.helpers';

const now = new Date('2026-12-09T12:00:00Z');

function row(patch: Partial<NotificationLogRowModel>): NotificationLogRowModel {
  return {
    id: 1, title: 'Aflæs vandmåler', body: 'Starter kl. 13:00', sdkSiteId: 3, workerName: 'Lone',
    propertyId: 1, propertyName: 'Lindegården', createdAtUtc: '2026-12-01T10:00:00Z', sendAtUtc: '2026-12-01T11:45:00Z',
    plannedStartUtc: '2026-12-01T12:00:00Z', sentAtUtc: '2026-12-01T11:45:03Z', withdrawnAtUtc: null,
    state: NotificationState.Sent, attempts: 1, lastError: null, updatedAtUtc: '2026-12-01T11:45:03Z', ...patch,
  };
}

function send(patch: Partial<NotificationLogDispatchModel>): NotificationLogDispatchModel {
  return {
    id: 7, dispatchedAtUtc: '2026-12-01T11:45:04Z', kind: NotificationDispatchKind.TaskReminder, deviceCount: 2,
    successCount: 1, failureCount: 1, prunedCount: 1, errorCode: 'unregistered',
    outcome: NotificationDispatchOutcome.Partial, unansweredCount: 0,
    failures: [{
      deviceTokenId: 11, platform: 'android', appVersion: '3.16.4', deviceModel: 'SM-A536B', osVersion: 'Android 14',
      errorCode: 'unregistered', pruned: true,
    }],
    ...patch,
  };
}

describe('notification overview: logged sends', () => {
  it('reminderSend is the last reminder send, never a withdraw', () => {
    const first = send({id: 1});
    const retry = send({id: 2});
    const withdraw = send({id: 3, kind: NotificationDispatchKind.TaskReminderWithdraw});
    expect(reminderSend(row({dispatches: [first, retry, withdraw]}))?.id).toBe(2);
    expect(reminderSend(row({dispatches: [withdraw]}))).toBeNull();
    expect(reminderSend(row({}))).toBeNull();
  });

  it('dispatchTimeline: sent to n, accepted by n (green), the pruned device amber, a rejected device red', () => {
    const entries = dispatchTimeline(send({
      deviceCount: 3, failureCount: 2, unansweredCount: 0,
      failures: [
        ...send({}).failures,
        {deviceTokenId: 12, platform: 'ios', appVersion: null, deviceModel: null, osVersion: null,
          errorCode: 'quota-exceeded', pruned: false},
      ],
    }));
    expect(entries.map((e) => [e.label, e.params, e.tone, e.code ?? null])).toEqual([
      ['Sent to {{count}} devices', {count: 3}, '', null],
      ['Accepted by Firebase on 1 device', {count: 1}, '', null],
      ['{{device}}: invalid token – removed', {device: 'SM-A536B'}, 'warn', 'unregistered'],
      ['{{device}}: rejected by Firebase', {device: 'ios'}, 'err', 'quota-exceeded'],
    ]);
    expect(JSON.stringify(entries)).not.toMatch(/deliver/i);
  });

  it('dispatchTimeline uses the singular keys for one device and the plural keys for two', () => {
    const one = dispatchTimeline(send({deviceCount: 1, successCount: 1, failureCount: 0, prunedCount: 0, failures: []}));
    expect(one.map((e) => e.label)).toEqual(['Sent to 1 device', 'Accepted by Firebase on 1 device']);
    const withdrawOne = dispatchTimeline(send({kind: NotificationDispatchKind.TaskReminderWithdraw, deviceCount: 1,
      successCount: 0, failureCount: 0, prunedCount: 0, failures: []}));
    expect(withdrawOne[0].label).toBe('Withdraw sent to 1 device');
    const two = dispatchTimeline(send({deviceCount: 2, successCount: 2, failureCount: 0, prunedCount: 0, failures: []}));
    expect(two.map((e) => e.label)).toEqual(['Sent to {{count}} devices', 'Accepted by Firebase on {{count}} devices']);
    expect(dispatchTimeline(send({deviceCount: 1, successCount: 0, failureCount: 1, failures: [], unansweredCount: 1}))
      .at(-1)?.label).toBe('1 device failed without an answer per device');
    expect(dispatchTimeline(send({deviceCount: 2, successCount: 0, failureCount: 2, failures: [], unansweredCount: 2}))
      .at(-1)?.label).toBe('{{count}} devices failed without an answer per device');
  });

  it('deviceCountKey: count 1 is the singular key, any other count (also 0 and null) the plural key', () => {
    const plural = '{{count}} devices not tried';
    expect(deviceCountKey(plural, 1)).toBe('1 device not tried');
    expect(deviceCountKey(plural, 2)).toBe(plural);
    expect(deviceCountKey(plural, 0)).toBe(plural);
    expect(deviceCountKey(plural, null)).toBe(plural);
    expect(deviceCountKey('Not sent yet – {{count}} devices would get it now.', 1))
      .toBe('Not sent yet – 1 device would get it now.');
  });

  it('dispatchTimeline: no device is one red entry; a prune-only line has no code; unanswered failures are red', () => {
    expect(dispatchTimeline(send({deviceCount: 0, successCount: 0, failureCount: 0, prunedCount: 0, failures: [],
      errorCode: 'no-devices'}))).toEqual([
      {atUtc: '2026-12-01T11:45:04Z', label: 'No device to send to', tone: 'err', code: 'no-devices'},
    ]);
    const pruneOnly = dispatchTimeline(send({failures: [{...send({}).failures[0], errorCode: 'pruned'}]}));
    expect(pruneOnly.find((e) => e.tone === 'warn')?.code).toBeNull();
    const unanswered = dispatchTimeline(send({successCount: 0, failureCount: 2, failures: [], unansweredCount: 2,
      errorCode: 'credential-missing'}));
    expect(unanswered.at(-1)).toMatchObject({tone: 'err', code: 'credential-missing', params: {count: 2}});
  });

  it('names a device by model, then platform, skipping empty strings; else the caller\'s "Unknown device"', () => {
    const f = send({}).failures[0];
    expect(deviceName(f)).toBe('SM-A536B');
    expect(deviceName({...f, deviceModel: ''})).toBe('android');
    expect(deviceName({...f, deviceModel: '', platform: ''})).toBeNull();
    const entries = dispatchTimeline(send({failures: [{...f, deviceModel: '', platform: null}]}), 'Ukendt enhed');
    expect(entries.find((e) => e.tone === 'warn')?.params).toEqual({device: 'Ukendt enhed'});
  });

  it('buildTimeline puts the send events in order and drops the row\'s own "Accepted by Firebase" for the logged one', () => {
    const labels = buildTimeline(row({dispatches: [send({})]}), now).map((e) => e.label);
    expect(labels).toEqual([
      'Planned', 'Due to be sent', 'Sent to {{count}} devices', 'Accepted by Firebase on 1 device',
      '{{device}}: invalid token – removed', 'Task starts',
    ]);
    expect(buildTimeline(row({dispatches: []}), now).map((e) => e.label)).toContain('Accepted by Firebase');
    const failedSend = send({successCount: 0, failureCount: 2, prunedCount: 0, failures: [], unansweredCount: 2});
    expect(buildTimeline(row({dispatches: [failedSend]}), now).map((e) => e.label)).toContain('Accepted by Firebase');
  });

  it('buildTimeline marks done steps "" (green), future steps "future" (grey outline)', () => {
    const t = buildTimeline(row({
      state: NotificationState.Pending, sentAtUtc: null, sendAtUtc: '2026-12-09T13:00:00Z',
      plannedStartUtc: '2026-12-09T13:15:00Z', dispatches: [],
    }), now);
    expect(t.map((e) => [e.label, e.tone])).toEqual([
      ['Planned', ''], ['Due to be sent', 'future'], ['Task starts', 'future'],
    ]);
  });

  it('rowDevices: the last send\'s dots, hollow dots for a waiting reminder, null when unknown', () => {
    expect(rowDevices(row({dispatches: [send({})]}))).toEqual({dots: ['ok', 'warn'], count: 2});
    expect(rowDevices(row({state: NotificationState.Pending, dispatches: [], targetDeviceCount: 2})))
      .toEqual({dots: ['none', 'none'], count: 2});
    expect(rowDevices(row({state: NotificationState.Pending, targetDeviceCount: 0}))).toEqual({dots: [], count: 0});
    expect(rowDevices(row({dispatches: [], targetDeviceCount: null}))).toBeNull();
    expect(rowDevices(row({targetDeviceCount: 8}))).toEqual({dots: Array(8).fill('none'), count: 8});
    expect(rowDevices(row({targetDeviceCount: 20}))).toEqual({dots: [], count: 20});
    expect(rowDevices(row({dispatches: [send({deviceCount: 20, successCount: 20, failureCount: 0, prunedCount: 0,
      failures: []})]}))).toEqual({dots: [], count: 20});
  });
});
