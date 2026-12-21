import {NgModule} from '@angular/core';
import {RouterModule} from '@angular/router';
import {SharedCalendarPublicPageComponent} from './components/shared-calendar-public-page/shared-calendar-public-page.component';
import {SharedCalendarPublicService} from './shared-calendar-public.service';

/**
 * /p/kalender: loaded by the host's public `p` route, which takes the path from this plugin's public.routes.ts
 * (collected by the host's scripts/collect-public-routes.mjs). The page is standalone; the module only routes to it and provides its service.
 */
@NgModule({
  imports: [RouterModule.forChild([{path: '', component: SharedCalendarPublicPageComponent}])],
  providers: [SharedCalendarPublicService],
})
export class SharedCalendarPublicModule {}
