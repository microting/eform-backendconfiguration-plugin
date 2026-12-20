import {NgModule} from '@angular/core';
import {RouterModule} from '@angular/router';
import {SharedCalendarPublicPageComponent} from './components/shared-calendar-public-page/shared-calendar-public-page.component';
import {SharedCalendarPublicService} from './shared-calendar-public.service';

/**
 * /p/kalender: loaded by the host's public `p` route (the path is inserted at `// INSERT PUBLIC ROUTES HERE` by
 * testinginstallpn). The page is standalone; the module only routes to it and provides its service.
 */
@NgModule({
  imports: [RouterModule.forChild([{path: '', component: SharedCalendarPublicPageComponent}])],
  providers: [SharedCalendarPublicService],
})
export class SharedCalendarPublicModule {}
