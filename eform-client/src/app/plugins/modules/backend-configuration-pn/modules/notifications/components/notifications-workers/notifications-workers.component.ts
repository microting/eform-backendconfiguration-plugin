import {DatePipe} from '@angular/common';
import {Component, Input, OnChanges} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIcon} from '@angular/material/icon';
import {MatSlideToggle} from '@angular/material/slide-toggle';
import {TranslatePipe} from '@ngx-translate/core';
import {NotificationLogDevicesModel, NotificationLogWorkerModel} from '../../../../models';
import {
  StripTone,
  WORKER_HEALTH_META,
  WorkerHealth,
  initials,
  stripTone,
  workerHealth,
} from '../../notifications.helpers';

interface WorkerCard {
  worker: NotificationLogWorkerModel;
  health: WorkerHealth;
  initials: string;
  tones: StripTone[];
}

/**
 * Variant B: one card per worker with their eForm app installs and a 14-day strip of their reminders. Every strip cell
 * has a title and an aria-label with its numbers, so the strip is not colour only. Never shows a device token.
 */
@Component({
  selector: 'app-notifications-workers',
  imports: [DatePipe, FormsModule, MatIcon, MatSlideToggle, TranslatePipe],
  templateUrl: './notifications-workers.component.html',
  styleUrls: ['./notifications-workers.component.scss'],
})
export class NotificationsWorkersComponent implements OnChanges {
  @Input() devices: NotificationLogDevicesModel | null = null;
  @Input() loading = false;

  readonly healthMeta = WORKER_HEALTH_META;
  onlyProblems = false;
  cards: WorkerCard[] = [];

  ngOnChanges(): void {
    this.cards = (this.devices?.workers ?? []).map((worker) => ({
      worker,
      health: workerHealth(worker),
      initials: initials(worker.workerName),
      tones: worker.days.map(stripTone),
    }));
  }

  get visibleCards(): WorkerCard[] {
    return this.onlyProblems ? this.cards.filter((c) => c.health !== 'ok') : this.cards;
  }

  deviceIcon(platform: string | null, model: string | null): string {
    if (/tab|ipad/i.test(model ?? '')) {
      return 'tablet_android';
    }
    if (platform) {
      return 'smartphone';
    }
    return 'devices_other';
  }
}
