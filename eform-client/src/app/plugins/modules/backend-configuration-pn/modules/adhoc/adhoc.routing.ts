import {NgModule} from '@angular/core';
import {RouterModule, Routes} from '@angular/router';
import {AdhocContainerComponent, AdhocRulesComponent} from './components';
import {adhocLeaveGuard} from './adhoc-leave.guard';

// The list (filters, folder pane, table) is embedded directly in
// AdhocContainerComponent's own template rather than as a routed child (see
// its class-doc comment) - only Regler is an actual nested route, rendered
// through the container's <router-outlet>, so it has a deep link and
// back/forward. The old Historik page is gone (its tasks are on the
// Udførte/Arkiverede tabs); `history` lands on the list for old bookmarks.
export const routes: Routes = [
  {
    path: '',
    component: AdhocContainerComponent,
    canDeactivate: [adhocLeaveGuard],
    children: [
      {path: 'rules', component: AdhocRulesComponent},
      {path: 'history', redirectTo: '', pathMatch: 'full'},
    ],
  },
];

@NgModule({
  imports: [RouterModule.forChild(routes)],
  exports: [RouterModule],
})
export class AdhocRouting {}
