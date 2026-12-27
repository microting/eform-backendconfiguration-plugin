import {Component, Input} from '@angular/core';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {NotificationSendLogDetailModel, NotificationSendLogFailureModel, NotificationSendLogRowModel} from '../../../../models';
import {deviceCountKey, deviceIcon, deviceName, untriedDevices} from '../../notifications.helpers';

/** The counters of one logged send that the panel needs (a send-log row or a reminder's logged send). */
export type DeviceAnswersSend = Pick<NotificationSendLogRowModel,
  'deviceCount' | 'successCount' | 'failureCount' | 'errorCode'>;

/**
 * "Firebase answer per device" of one logged send: the accepted devices as one count (the send log keeps no line per
 * accepted device), then one card per failed or pruned device, the failures without a device answer and the devices
 * never tried. Shared by the send log and the overview table. "Accepted by Firebase", never "delivered".
 */
@Component({
  selector: 'app-notification-device-answers',
  imports: [MatIcon, TranslatePipe],
  templateUrl: './notification-device-answers.component.html',
  styleUrls: ['./notification-device-answers.component.scss'],
})
export class NotificationDeviceAnswersComponent {
  @Input({required: true}) send!: DeviceAnswersSend;
  @Input({required: true}) detail!: NotificationSendLogDetailModel;

  readonly deviceIcon = deviceIcon;
  readonly deviceName = deviceName;
  readonly untriedDevices = untriedDevices;
  readonly deviceCountKey = deviceCountKey;

  /** "android Android 14": the platform and OS version the device had at send time. */
  deviceMeta(failure: NotificationSendLogFailureModel): string {
    return [failure.platform, failure.osVersion].filter(Boolean).join(' ') || '–';
  }
}
