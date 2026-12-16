import {NgModule} from '@angular/core';
import {NotificationsRouting} from './notifications.routing';
import {NotificationsPageComponent} from './components';

/**
 * Notification dashboard, phase 1 (admin only: IsAdminGuard on the plugin route, admin-only API). The components are
 * standalone; the module only carries the lazy route, like the task-list module.
 */
@NgModule({
  imports: [NotificationsRouting, NotificationsPageComponent],
})
export class NotificationsModule {}
