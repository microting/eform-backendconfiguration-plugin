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
// The list's own empty-path child route renders nothing (the list is in the
// container's template); it exists so that leaving the list for Regler - also
// by browser back/forward, which only swaps the child route - runs the
// "Kassér ændringer?" guard for the side panel's unsaved work.
export const routes: Routes = [
  {
    path: '',
    component: AdhocContainerComponent,
    canDeactivate: [adhocLeaveGuard],
    children: [
      {path: '', pathMatch: 'full', children: [], canDeactivate: [adhocLeaveGuard]},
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
