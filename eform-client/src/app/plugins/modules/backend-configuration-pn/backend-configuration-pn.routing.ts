import { NgModule } from '@angular/core';
import { RouterModule, Routes } from '@angular/router';
import { AuthGuard, IsAdminGuard, PermissionGuard } from 'src/app/common/guards';
import {
  GoogleDriveAccountsComponent,
  GoogleDriveOAuthFinishComponent,
  PropertiesContainerComponent,
  PropertyAreasComponent, ReportContainerComponent,
} from './components';
import { BackendConfigurationPnClaims } from './enums';
import { BackendConfigurationPnLayoutComponent } from './layouts';
import { complianceModuleGuard } from './modules/compliance-module/compliance-module.guard';

export const routes: Routes = [
  {
    path: '',
    component: BackendConfigurationPnLayoutComponent,
    canActivate: [PermissionGuard],
    data: {
      requiredPermission:
        BackendConfigurationPnClaims.accessBackendConfigurationPlugin,
    },
    children: [
      {
        path: 'properties',
        canActivate: [PermissionGuard],
        data: {
          requiredPermission: BackendConfigurationPnClaims.getProperties,
        },
        component: PropertiesContainerComponent,
      },
      {
        path: 'property-areas/:propertyId',
        canActivate: [AuthGuard],
        component: PropertyAreasComponent,
      },
      {
        path: 'property-workers',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/property-workers/property-workers.module').then(
            (m) => m.PropertyWorkersModule
          ),
      },
      {
        path: 'area-rules',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/area-rules/area-rules.module').then(
            (m) => m.AreaRulesModule
          ),
      },
      {
        path: 'compliances',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/compliance/compliance.module').then(
            (m) => m.CompliancesModule
          ),
      },
      {
        path: 'task-worker-assignments',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/task-worker-assignments/task-worker-assignments.module').then(
            (m) => m.TaskWorkerAssignmentsModule
          ),
      },
      {
        // Intentionally open to every user of this plugin (spec
        // 2026-08-24-adhoc-tasks-unrestricted-access-design). The
        // adhoc_enable claim was never granted to non-admin roles and is
        // enforced nowhere server-side, so the guard only ever cancelled
        // navigation for the users who were supposed to use the page.
        // The parent route still requires backend_configuration_plugin_access.
        // AuthGuard is deliberate — it is the explicit "open to any logged-in
        // user" pattern also used by calendar, compliances and
        // property-workers. Do not re-add PermissionGuard or a
        // requiredPermission here.
        path: 'adhoc-tasks',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/adhoc/adhoc.module').then(
            (m) => m.AdhocModule
          ),
      },
      {
        path: 'task-management',
        canActivate: [PermissionGuard],
        data: {
          requiredPermission: BackendConfigurationPnClaims.enableTaskManagement,
        },
        loadChildren: () =>
          import('./modules/task-management/task-management.module').then(
            (m) => m.TaskManagementModule
          ),
      },
      {
        path: 'task-tracker',
        /*canActivate: [PermissionGuard],*/
        loadChildren: () =>
          import('./modules/task-tracker/task-tracker.module').then(
            (m) => m.TaskTrackerModule
          ),
      },
      {
        path: 'documents',canActivate: [PermissionGuard],
        data: {
          requiredPermission: BackendConfigurationPnClaims.enableDocumentManagement,
        },
        loadChildren: () =>
          import('./modules/documents/documents.module').then(
            (m) => m.DocumentsModule
          ),
      },
      {
        path: 'reportsv2',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/reports/reports.module').then(
            (m) => m.ReportsModule
          ),
      },
      {
        path: 'reports',
        canActivate: [AuthGuard],
        component: ReportContainerComponent,
      },
      {
        path: 'reports/:dateFrom/:dateTo',
        canActivate: [AuthGuard],
        component: ReportContainerComponent,
      },
      {
        path: 'case',
        loadChildren: () =>
          import('./components/backend-configuration-case/backend-configuration-case.module').then(
            (m) => m.BackendConfigurationCaseModule
          ),
      },
      {
        path: 'files',
/*        canActivate: [PermissionGuard],
        data: {
          requiredPermission: BackendConfigurationPnClaims.enableFilesManagement,
        },*/
        loadChildren: () =>
          import('./modules/files/files.module').then(
            (m) => m.FilesModule
          ),
      },
      {
        path: 'task-wizard',
        /*canActivate: [PermissionGuard],*/
        loadChildren: () =>
          import('./modules/task-wizard/task-wizard.module').then(
            (m) => m.TaskWizardModule
          ),
      },
      {
        path: 'statistics',
        /*canActivate: [PermissionGuard],*/
        loadChildren: () =>
          import('./modules/statistics/statistics.module').then(
            (m) => m.StatisticsModule
          ),
      },
      {
        path: 'calendar',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/calendar/calendar.module').then(
            (m) => m.CalendarModule
          ),
      },
      {
        path: 'calendar-task-list',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/calendar-task-list/calendar-task-list.module').then(
            (m) => m.CalendarTaskListModule
          ),
      },
      {
        // Standalone Compliance page (#1160/#1163).
        //
        // Deliberately a sibling of 'compliances', not a child: that module's
        // routing table (modules/compliance/compliance.routing.ts) declares
        // ':propertyId' FIRST, and Angular matches in declaration order, so any
        // new single-segment literal under 'compliances' would be swallowed and
        // rendered as CompliancesContainerComponent with a garbage propertyId.
        // 'compliances/case/...' only survives because it is always seven
        // segments deep in practice. Reordering that table would be the clean
        // fix, but it is load-bearing for task-tracker and is out of scope here.
        //
        // Deliberately AuthGuard, not PermissionGuard/IsAdminGuard: decision 6
        // in #1160 makes this page available to every authenticated user of the
        // plugin. The parent route already enforces
        // backend_configuration_plugin_access, which is the whole boundary.
        // Same explicit "open to any logged-in plugin user" marker as
        // adhoc-tasks above. Do not add a requiredPermission here.
        path: 'compliance-report',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/compliance-report/compliance-report.module').then(
            (m) => m.ComplianceReportModule
          ),
      },
      {
        // #1302 — open to every logged-in user (was IsAdminGuard). A `user`
        // role gets the page without the batch UI (the page reads
        // selectAuthIsAdmin); the batch endpoints stay admin-only server-side
        // (TaskListController), rename/purge-orphan-tags are open to users
        // (TaskListUserController), reads/edits go through CalendarController.
        path: 'task-list',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/task-list/task-list.module').then(
            (m) => m.TaskListModule
          ),
      },
      {
        // Tail biting (halebid) web admin, sub-project 3 of spec 2026-10-04-halebid-app-design.
        // Open to every logged-in plugin user like calendar and compliances: the data is
        // guarded server-side per property (worker or tail-bite manager, spec §7.1).
        path: 'tail-bite',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/tail-bite/tail-bite.module').then(
            (m) => m.TailBiteModule
          ),
      },
      {
        // flutter-chemistry Kemi web screens W1-W6 (Plan E). AuthGuard only, the
        // same "open to any logged-in plugin user" marker as adhoc-tasks: the
        // root route enforces backend_configuration_plugin_access and the Kemi
        // REST controllers enforce the same policy plus the first-user gate
        // (until GA). Web users are eForm web admins; worker chemical flags do
        // not apply to them (spec section 8).
        path: 'chemicals',
        canActivate: [AuthGuard],
        loadChildren: () =>
          import('./modules/chemicals/chemicals.module').then(
            (m) => m.ChemicalsModule
          ),
      },
      {
        // Notification dashboard, phase 1 (task reminders). Admin only, unlike its neighbours: it shows every
        // worker's reminders and devices. NotificationLogController is [Authorize(Roles = Admin)] too, and the
        // menu entry carries the admin security group (PluginMenuSyncService.ApplyAdminOnly).
        path: 'notifications',
        canActivate: [IsAdminGuard],
        loadChildren: () =>
          import('./modules/notifications/notifications.module').then(
            (m) => m.NotificationsModule
          ),
      },
      {
        // The plugin settings page the host's Plugins page links to (/plugins/<plugin>/settings): the "Compliance (ny)"
        // switch. Admin only. Deliberately without complianceModuleGuard: this is where the module is turned on.
        // Switching is first user only (the PUT's [FirstUserOnly]); other admins see the state read only.
        path: 'settings',
        canActivate: [AuthGuard, IsAdminGuard],
        loadComponent: () =>
          import('./modules/plugin-settings/plugin-settings-page.component').then(
            (m) => m.BackendConfigurationPluginSettingsPageComponent
          ),
      },
      {
        // "Medarbejdere › Opsætning" (R12): a sibling of compliance-module/workers, for the reason given there.
        path: 'compliance-module/workers/setup',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/worker-functions-page/worker-functions-page.component').then(
            (m) => m.ComplianceWorkerFunctionsPageComponent
          ),
      },
      {
        // The old address of "Medarbejdere › Oversigt" (M1): the menu links to workers/overview, because the host marks
        // a menu link active on every URL it prefixes and "workers" prefixes "workers/setup". Kept for bookmarks and
        // the pages that link here; the query string is carried over.
        path: 'compliance-module/workers',
        pathMatch: 'full',
        redirectTo: 'compliance-module/workers/overview',
      },
      {
        // Compliance module (new), "Medarbejdere" (R9), with the module's guards. A sibling of 'compliance-module' and
        // declared before it (Angular matches in declaration order), not a child in compliance-module.routing.ts:
        // that table's spec pins its children. The menu's "Medarbejdere › Oversigt" links here (M1).
        path: 'compliance-module/workers/overview',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/workers-page/workers-page.component').then(
            (m) => m.ComplianceWorkersPageComponent
          ),
      },
      {
        // The old address of "Ejendomme › Oversigt" (M1), redirected for the reason given at compliance-module/workers:
        // "properties" prefixes "properties/setup". Full match only, so the card and the matrix keep their routes.
        path: 'compliance-module/properties',
        pathMatch: 'full',
        redirectTo: 'compliance-module/properties/overview',
      },
      {
        // "Ejendomme" (R7): a sibling of compliance-module/workers/overview for the same reason. It has no children.
        // Declared before properties/:id, which would otherwise take "overview" for a property id.
        path: 'compliance-module/properties/overview',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/properties-page/properties-page.component').then(
            (m) => m.CompliancePropertiesPageComponent
          ),
      },
      {
        // "Grupper" (R11): a sibling of compliance-module/workers for the same reason.
        path: 'compliance-module/worker-groups',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/worker-groups-page/worker-groups-page.component').then(
            (m) => m.ComplianceWorkerGroupsPageComponent
          ),
      },
      {
        // "Ejendomme › Opsætning" (R5), read only: a sibling of compliance-module/workers for the same reason.
        path: 'compliance-module/properties/setup',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/area-matrix-page/area-matrix-page.component').then(
            (m) => m.ComplianceAreaMatrixPageComponent
          ),
      },
      {
        // The property card (R6): a sibling of compliance-module/workers for the same reason. `?tab=` opens a tab.
        // Its address is under no menu item, so `menuLink` has the host menu mark Ejendomme › Oversigt.
        path: 'compliance-module/properties/:id',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        data: {menuLink: '/plugins/backend-configuration-pn/compliance-module/properties/overview'},
        loadComponent: () =>
          import('./modules/compliance-module/components/property-card-page/property-card-page.component').then(
            (m) => m.CompliancePropertyCardPageComponent
          ),
      },
      {
        // "Egenkontrol › Program › Miljøtilsyn" (E3): the property list, a sibling of compliance-module/workers for the
        // reason given there. Under program/, so the menu keeps Egenkontrol marked.
        path: 'compliance-module/program/miljoetilsyn',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/miljoetilsyn-page/miljoetilsyn-page.component').then(
            (m) => m.ComplianceMiljoetilsynPageComponent
          ),
      },
      {
        // Miljøtilsyn step 1 (E3) for `?propertyIds=1,2`: a sibling for the same reason.
        path: 'compliance-module/program/miljoetilsyn/setup',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/miljoetilsyn-setup-page/miljoetilsyn-setup-page.component').then(
            (m) => m.ComplianceMiljoetilsynSetupPageComponent
          ),
      },
      {
        // Miljøtilsyn steps 2 (Staldafsnit) and 3 (Tjeklister), E4, for `?propertyIds=1,2`: siblings for the same reason.
        path: 'compliance-module/program/miljoetilsyn/setup/sections',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/miljoetilsyn-sections-page/miljoetilsyn-sections-page.component').then(
            (m) => m.ComplianceMiljoetilsynSectionsPageComponent
          ),
      },
      {
        path: 'compliance-module/program/miljoetilsyn/setup/templates',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadComponent: () =>
          import('./modules/compliance-module/components/miljoetilsyn-templates-page/miljoetilsyn-templates-page.component').then(
            (m) => m.ComplianceMiljoetilsynTemplatesPageComponent
          ),
      },
      {
        // Compliance module (new): admin only, and only while the module is on for this tenant. Off, the guard
        // sends the user to the start page; the API answers 404 too (ComplianceModuleFilter) and the menu entry is
        // listed only while it is on.
        path: 'compliance-module',
        canActivate: [AuthGuard, IsAdminGuard, complianceModuleGuard],
        loadChildren: () =>
          import('./modules/compliance-module/compliance-module.routing').then(
            (m) => m.routes
          ),
      },
      {
        // Google OAuth popup landing route. The backend's
        // GoogleDriveController.OAuthFinish redirects here with either
        // ?gdrive_success=true or ?gdrive_err=<reason>. The component
        // posts a `gd_oauth_done` message to window.opener (the calendar
        // attach-file modal) and then closes itself.
        path: 'google-drive-oauth-finish',
        canActivate: [AuthGuard],
        component: GoogleDriveOAuthFinishComponent,
      },
      {
        // PR-8 settings: connected-accounts panel. Standalone top-level
        // route — the plugin doesn't have an existing settings page to
        // splice into, and a deep-linkable URL keeps the disconnect flow
        // back-button-friendly.
        path: 'google-drive-accounts',
        canActivate: [AuthGuard],
        component: GoogleDriveAccountsComponent,
      },
    ],
  },
];

@NgModule({
  imports: [RouterModule.forChild(routes)],
  exports: [RouterModule],
})
export class BackendConfigurationPnRouting {}
