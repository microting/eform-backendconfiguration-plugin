import {describe, it, expect, beforeEach} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {enUS} from '../../../../i18n/enUS';
import {NotificationLogDevicesModel} from '../../../../models';
import {NotificationsWorkersComponent} from './notifications-workers.component';

const days = (failedOn: number) => Array.from({length: 14}, (_, i) => ({
  day: `2026-${i < 5 ? '11' : '12'}-${String(i < 5 ? 26 + i : i - 4).padStart(2, '0')}`,
  sent: i === failedOn ? 0 : 1, failed: i === failedOn ? 1 : 0, expired: 0, pending: 0,
}));

const model: NotificationLogDevicesModel = {
  workers: [
    {
      sdkSiteId: 1, workerName: 'Mette Kjær Jensen', days: days(13),
      devices: [{
        platform: 'android', deviceModel: 'SM-S901B', osVersion: 'Android 14', appVersion: '3.18.2',
        lastSeenAt: '2026-12-09T08:00:00Z', taskReminders: true, appBadge: false, hasPushToken: true,
      }],
    },
    {sdkSiteId: 2, workerName: 'Peter Holm', days: days(-1), devices: []},
  ],
};

/** Variant B in the DOM: every strip cell has a text alternative, and a worker without a device says so. */
describe('NotificationsWorkersComponent (DOM)', () => {
  let el: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [TranslateModule.forRoot(), NotificationsWorkersComponent]});
    // The plugin's own English texts, so the cell labels are interpolated as in the app.
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('en', enUS);
    translate.use('en');
    const fixture = TestBed.createComponent(NotificationsWorkersComponent);
    fixture.componentRef.setInput('devices', model);
    fixture.detectChanges();
    el = fixture.nativeElement;
  });

  it('gives every strip cell an aria-label and a title with its numbers, not colour only', () => {
    const cells = Array.from(el.querySelectorAll<HTMLElement>('#notificationsWorker-1 .nw-cell'));
    expect(cells).toHaveLength(14);
    for (const cell of cells) {
      expect(cell.getAttribute('aria-label')).toMatch(/\d+ accepted, \d+ failed, \d+ expired, \d+ waiting$/);
      expect(cell.getAttribute('title')).toBe(cell.getAttribute('aria-label'));
    }
    expect(cells[13].getAttribute('aria-label')).toBe('09.12: 0 accepted, 1 failed, 0 expired, 0 waiting');
    expect(cells[13].classList).toContain('nw-err');
  });

  it('shows the device without any token, and says when a worker has no device', () => {
    expect(el.querySelector('#notificationsWorker-1')!.textContent).toContain('SM-S901B');
    expect(el.textContent).not.toMatch(/fcm|token/i);
    expect(el.querySelector('#notificationsWorker-2')!.textContent).toContain('No registered device');
  });
});
