/*
The MIT License (MIT)

Copyright (c) 2007 - 2021 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/


using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Infrastructure.Models.TaskManagement;
using BackendConfiguration.Pn.Services.ChemicalReporting;
using Microting.eForm.Infrastructure.Models;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Factories;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using QuestPDF.Infrastructure;
using Sentry;

namespace BackendConfiguration.Pn;

using ChemicalsBase.Infrastructure;
using ChemicalsBase.Infrastructure.Data.Factories;
using Infrastructure.Data.Seed;
using Infrastructure.Data.Seed.Data;
using Infrastructure.Models.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Database.Extensions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.eFormApi.BasePn.Infrastructure.Settings;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Factories;
using Microting.eFormCaseTemplateBase.Infrastructure.Data;
using Microting.eFormCaseTemplateBase.Infrastructure.Data.Factories;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data;
using Services.BackendConfigurationAreaRulePlanningsService;
using Services.BackendConfigurationAreaRulesService;
using Services.BackendConfigurationAssignmentWorkerService;
using Services.BackendConfigurationCalendarService;
using Services.BackendConfigurationCaseService;
using Services.BackendConfigurationComplianceReportService;
using Services.BackendConfigurationCompliancesService;
using Services.BackendConfigurationDocumentService;
using Services.BackendConfigurationFilesService;
using Services.BackendConfigurationFileTagsService;
using Services.BackendConfigurationLocalizationService;
using Services.BackendConfigurationPropertiesService;
using Services.BackendConfigurationPropertyAreasService;
using Services.BackendConfigurationReportService;
using Services.BackendConfigurationStatsService;
using Services.BackendConfigurationTaskListService;
using Services.BackendConfigurationTaskManagementService;
using Services.BackendConfigurationTaskTrackerService;
using Services.BackendConfigurationTaskWizardService;
using Services.ChemicalInventoryService;
using Services.ExcelService;
using Services.GoogleDrive;
using Services.TaskUpdateCompletionService;
using Services.WordService;
using Services.WorkorderCaseGroupIdBackfillService;
using Services.CalendarConfigurationBackfillService;
using Services.AreaRulePlanningTagPurgeService;
using Services.SecurityGroupBackfillService;
using Services.Leder;
using Services.PluginMenuSyncService;
using Services.ComplianceModule;
using Services.LiveChanges;
using Services.LiveFeed;
using Services.TaskReminders;
using Services.ComplianceReports;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

public class EformBackendConfigurationPlugin : IEformPlugin
{
    public string Name => "Microting Backend Configuration Plugin";
    /// <summary>This plugin's PluginId (EformPlugins.PluginId).</summary>
    internal const string Id = "eform-backend-configuration-plugin";

    public string PluginId => Id;
    public string PluginPath => PluginAssembly().Location;
    public string PluginBaseUrl => "backend-configuration-pn";
    private string _connectionString;

    public Assembly PluginAssembly()
    {
        return typeof(EformBackendConfigurationPlugin).GetTypeInfo().Assembly;
    }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddGrpc();
        // Live-update hints (package 10): SignalR hub + ILiveNotifier.
        services.AddBackendConfigurationLiveHub();
        // ... and their publishers: SaveChanges interceptors + the scoped collector (Services/LiveChanges).
        services.AddBackendConfigurationLiveChanges();
        // ... and the reader of the background service's change feed (a hosted service).
        services.AddBackendConfigurationLiveFeed();
        // Task reminders (package 12): the planner that fills the outbox the service delivers.
        services.AddBackendConfigurationTaskReminders();
        // 4c, p4s6: the monthly update of saved control reports (a hosted service; idle while the module is off).
        services.AddBackendConfigurationControlReports();
        Services.BackendConfigurationAdhocService.LegacyMigration.AdhocLegacyMigrationRegistration
            .AddAdhocLegacyMigrationWorker(services);
        services.AddTransient<Services.UserPropertyAccess.IBackendConfigurationUserPropertyAccess,
            Services.UserPropertyAccess.BackendConfigurationUserPropertyAccess>();
        services.AddTransient<Services.GrpcServices.IGrpcSiteResolver,
            Services.GrpcServices.GrpcSiteResolver>();
        // Live sync phase 1: the interfaces resolve to decorators that send a live hint after every task write.
        services.AddTransient<Services.BackendConfigurationAdhocService.BackendConfigurationAdhocService>();
        services.AddTransient<Services.BackendConfigurationAdhocService.IBackendConfigurationAdhocService,
            Services.BackendConfigurationAdhocService.LiveSync.SignallingAdhocService>();
        services.AddTransient<Services.BackendConfigurationAdhocService.Folders.AdhocFolderService>();
        services.AddTransient<Services.BackendConfigurationAdhocService.Folders.IAdhocFolderService,
            Services.BackendConfigurationAdhocService.LiveSync.SignallingAdhocFolderService>();
        services.AddTransient<Services.BackendConfigurationAdhocService.Kpis.IAdhocKpiService,
            Services.BackendConfigurationAdhocService.Kpis.AdhocKpiService>();
        services.AddTransient<Services.BackendConfigurationAdhocService.IAdhocAdminService,
            Services.BackendConfigurationAdhocService.AdhocAdminService>();
        services.AddTransient<Services.BackendConfigurationAdhocService.IAdhocPhotoStorage,
            Services.BackendConfigurationAdhocService.AdhocPhotoStorage>();
        // Adhoc M6 (S1): the caller as an actor, and its roles per property; scoped so one request resolves once.
        services.AddScoped<Services.BackendConfigurationAdhocService.Access.IAdhocActorResolver,
            Services.BackendConfigurationAdhocService.Access.AdhocActorResolver>();
        services.AddScoped<Services.BackendConfigurationAdhocService.Access.IAdhocAccessResolver,
            Services.BackendConfigurationAdhocService.Access.AdhocAccessResolver>();
        services.AddScoped<Services.BackendConfigurationAdhocService.LiveSync.IAdhocLiveSyncGate,
            Services.BackendConfigurationAdhocService.LiveSync.AdhocLiveSyncGate>();
        // Live sync phase 1: the app sites that see a task, before and after each write.
        services.AddScoped<Services.BackendConfigurationAdhocService.LiveSync.IAdhocAudienceResolver,
            Services.BackendConfigurationAdhocService.LiveSync.AdhocAudienceResolver>();
        // ... and the scoped signal that collects it per request, delivered to every sink (the hub and the silent push).
        services.AddScoped<Services.BackendConfigurationAdhocService.LiveSync.IAdhocChangeSignal,
            Services.BackendConfigurationAdhocService.LiveSync.AdhocChangeSignal>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<
            Services.BackendConfigurationAdhocService.LiveSync.IAdhocChangeSink,
            Services.BackendConfigurationAdhocService.LiveSync.LiveHubAdhocChangeSink>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<
            Services.BackendConfigurationAdhocService.LiveSync.IAdhocChangeSink,
            Services.BackendConfigurationAdhocService.LiveSync.AdhocSilentPushSink>());
        // Adhoc M6 phase 4: where a leader without the app hears about a submitted task.
        services.AddScoped<Services.BackendConfigurationAdhocService.Notifications.IAdhocLeaderEmailResolver,
            Services.BackendConfigurationAdhocService.Notifications.AdhocLeaderEmailResolver>();
        services.AddScoped<Services.BackendConfigurationAdhocService.Notifications.IAdhocUserPrefsService,
            Services.BackendConfigurationAdhocService.Notifications.AdhocUserPrefsService>();
        // Adhoc M6 (S5): the submit-only rule.
        services.AddScoped<Services.BackendConfigurationAdhocService.Rules.IAdhocRuleEvaluator,
            Services.BackendConfigurationAdhocService.Rules.AdhocRuleEvaluator>();
        services.AddScoped<Services.BackendConfigurationAdhocService.Rules.IAdhocRuleService,
            Services.BackendConfigurationAdhocService.Rules.AdhocRuleService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddTransient<Services.TailBite.ITailBitePropertyLock, Services.TailBite.TailBitePropertyLock>();
        services.AddTransient<Services.TailBite.ITailBiteSnapshotLoader, Services.TailBite.TailBiteSnapshotLoader>();
        services.AddTransient<Services.TailBite.ITailBiteDecisionWriter, Services.TailBite.TailBiteDecisionWriter>();
        services.AddTransient<Services.TailBite.ITailBiteWorkerEmailCounter, Services.TailBite.TailBiteWorkerEmailCounter>();
        services.AddTransient<Services.TailBite.ITailBiteAccess, Services.TailBite.TailBiteAccess>();
        services.AddTransient<Services.TailBite.ITailBitePhotoStorage, Services.TailBite.TailBitePhotoStorage>();
        services.AddTransient<Services.TailBite.ITailBitePhotoQuery, Services.TailBite.TailBitePhotoQuery>();
        services.AddTransient<Services.TailBite.ITailBiteRegistrationService, Services.TailBite.TailBiteRegistrationService>();
        services.AddTransient<Services.TailBite.ITailBiteSetupService, Services.TailBite.TailBiteSetupService>();
        services.AddTransient<Services.TailBite.ITailBiteOutbreakService, Services.TailBite.TailBiteOutbreakService>();
        services.AddTransient<Services.TailBite.ITailBitePushSender, Services.TailBite.TailBitePushSender>();
        services.AddTransient<Services.TailBite.ITailBiteOutbreakNotifier, Services.TailBite.TailBiteOutbreakNotifier>();
        services.AddTransient<Services.TailBite.ITailBiteWebQueryService, Services.TailBite.TailBiteWebQueryService>();
        services.AddTransient<Services.TailBite.ITailBiteOverviewService, Services.TailBite.TailBiteOverviewService>();
        services.AddTransient<Services.TailBite.ITailBiteOutbreakPhotoService, Services.TailBite.TailBiteOutbreakPhotoService>();
        services.AddTransient<Services.TailBite.ITailBiteComplianceReportService, Services.TailBite.TailBiteComplianceReportService>();
        services.AddTransient<Services.TailBite.ITailBiteReportsService, Services.TailBite.TailBiteReportsService>();
        // flutter-chemistry: the inventory service, its readers and the chemicalbase client.
        services.AddChemicalInventory();
        services.AddTransient<IListedWorkerFilter, ListedWorkerFilter>();
        // flutter-chemistry Plan E: the digest preview and (later) the reports.
        services.AddChemicalReporting();
        services.AddTransient<Services.EventDeployService.IEventDeployService,
            Services.EventDeployService.EventDeployService>();
        // Field frequency: which earlier rounds count and which fields a round leaves out.
        services.AddTransient<Services.FieldFrequency.IRoundFieldsService,
            Services.FieldFrequency.RoundFieldsService>();
        // Transient, like the sibling DbContext-backed services here; see
        // PushNotificationService for why the credential is read per instance.
        services.AddTransient<Services.PushNotificationService.IPushNotificationService,
            Services.PushNotificationService.PushNotificationService>();
        // The adhoc live-sync silent pushes: the same sender keyed to the adhoc
        // app (FirebaseApp "microting-adhoc"). Transient for the same reason.
        services.AddTransient<Services.PushNotificationService.IAdhocPushNotificationService,
            Services.PushNotificationService.AdhocPushNotificationService>();
        // The calendar-change push hook. Transient like every other caller-side
        // service here; it holds only IServiceScopeFactory, and it opens a
        // scope of its OWN for the send rather than reusing the request's
        // pooled DbContext (see CalendarChangeNotifier).
        services.AddTransient<Services.CalendarChangeNotification.ICalendarChangeNotifier,
            Services.CalendarChangeNotification.CalendarChangeNotifier>();
        // The single owner of the live worker-tag membership rule. Three services (the
        // deploy resolver, the teams dropdown and the calendar's assignee filter) used to
        // spell that rule out separately — the dropdown and the filter identically, the
        // resolver one clause short — a gap that was known and deferred, not
        // undiscovered (the deferral was of the FIX, not a decision to omit). They all
        // go through this now, so they cannot be edited apart. Transient like the resolver
        // it feeds — it holds IEFormCoreService (opening its own SDK context per call) and the
        // scoped plugin DbContext for the property-scoped lookups (#1295).
        services.AddTransient<Services.WorkerTagMembership.IWorkerTagMembershipService,
            Services.WorkerTagMembership.WorkerTagMembershipService>();
        services.AddTransient<Services.CalendarAssignmentReconciliation.ICalendarAssignmentResolver,
            Services.CalendarAssignmentReconciliation.CalendarAssignmentResolver>();
        services.AddTransient<Services.CalendarAssignmentReconciliation.ICalendarAssignmentReconciliationService,
            Services.CalendarAssignmentReconciliation.CalendarAssignmentReconciliationService>();
        services.AddTransient<Services.CalendarOccurrenceRetraction.ICalendarOccurrenceRetractionService,
            Services.CalendarOccurrenceRetraction.CalendarOccurrenceRetractionService>();
        services.AddTransient<Services.CalendarPastSeriesBackfill.ICalendarPastSeriesBackfillService,
            Services.CalendarPastSeriesBackfill.CalendarPastSeriesBackfillService>();
        services.AddTransient<Services.PastOccurrenceCatchUp.IPastOccurrenceCatchUpService,
            Services.PastOccurrenceCatchUp.PastOccurrenceCatchUpService>();
        services.AddTransient<IBackendConfigurationAreaRulePlanningsService, BackendConfigurationAreaRulePlanningsService>();
        services.AddTransient<IBackendConfigurationAssignmentWorkerService, BackendConfigurationAssignmentWorkerService>();
        services.AddTransient<IBackendConfigurationTaskManagementService, BackendConfigurationTaskManagementService>();
        services.AddTransient<IBackendConfigurationPropertyAreasService, BackendConfigurationPropertyAreasService>();
        services.AddSingleton<IBackendConfigurationLocalizationService, BackendConfigurationLocalizationService>();
        services.AddTransient<IBackendConfigurationCompliancesService, BackendConfigurationCompliancesService>();
        services.AddTransient<IBackendConfigurationComplianceReportService, BackendConfigurationComplianceReportService>();
        services.AddTransient<Services.BackendConfigurationComplianceExportService.IBackendConfigurationComplianceExportService,
            Services.BackendConfigurationComplianceExportService.BackendConfigurationComplianceExportService>();
        services.AddTransient<IBackendConfigurationTaskTrackerService, BackendConfigurationTaskTrackerService>();
        services.AddTransient<IBackendConfigurationPropertiesService, BackendConfigurationPropertiesService>();
        services.AddTransient<IBackendConfigurationTaskWizardService, BackendConfigurationTaskWizardService>();
        services.AddTransient<Services.TaskTranslation.ITaskTranslationFiller, Services.TaskTranslation.TaskTranslationFiller>();
        services.AddTransient<IBackendConfigurationTaskListService, BackendConfigurationTaskListService>();
        services.AddTransient<Services.ComplianceRollouts.ITaskWizardCoreCreator>(sp =>
            (BackendConfigurationTaskWizardService)sp.GetRequiredService<IBackendConfigurationTaskWizardService>());
        services.AddTransient<Services.ComplianceRollouts.IControlTaskUpdateModelSource>(sp =>
            (BackendConfigurationTaskListService)sp.GetRequiredService<IBackendConfigurationTaskListService>());
        services.AddTransient<IBackendConfigurationAreaRulesService, BackendConfigurationAreaRulesService>();
        services.AddTransient<IBackendConfigurationDocumentService, BackendConfigurationDocumentService>();
        services.AddTransient<IBackendConfigurationReportService, BackendConfigurationReportService>();
        // Scoped, not transient: the caller's archive context (D7, groups) is resolved once per request and shared
        // by ArchiveAccessFilterAttribute and every archive service in that request.
        services.AddScoped<Services.ArchiveAccess.IArchiveAccessService, Services.ArchiveAccess.ArchiveAccessService>();
        // Scoped: the Leder check is resolved once per request and shared by the archive access context,
        // [ArchiveManager] and the Medarbejdere guards.
        services.AddScoped<Services.Leder.ILederService, Services.Leder.LederService>();
        services.AddTransient<Services.ArchiveFolders.IArchiveFoldersService, Services.ArchiveFolders.ArchiveFoldersService>();
        services.AddTransient<IBackendConfigurationFilesService, BackendConfigurationFilesService>();
        // Singletons: the verifier holds the replay store, the provider caches the customer number.
        services.AddSingleton<Services.InboundMail.InboundMailRequestVerifier>();
        services.AddSingleton<Services.InboundMail.ICustomerNoProvider, Services.InboundMail.CustomerNoProvider>();
        services.AddTransient<Services.FileArchive.IArchiveStorage, Services.FileArchive.CoreArchiveStorage>();
        services.AddTransient<Services.FileArchive.IFileArchiver, Services.FileArchive.FileArchiver>();
        services.AddTransient<Services.FileArchive.IArchiveReplacer, Services.FileArchive.ArchiveReplacer>();
        services.AddTransient<Services.InboundMail.SenderVerdictResolver>();
        services.AddTransient<Services.InboundMail.IInboxHubService, Services.InboundMail.InboxHubService>();
        services.AddTransient<Services.InboundMail.IInboxService, Services.InboundMail.InboxService>();
        services.AddTransient<Services.InboundMail.IInboxSettingsService, Services.InboundMail.InboxSettingsService>();
        // Signed outbound calls to the central inbound mail service; the manager waits on them.
        services.AddHttpClient<Services.InboundMail.IInboundMailHubClient, Services.InboundMail.InboundMailHubClient>(
            http => http.Timeout = TimeSpan.FromSeconds(15));
        services.AddTransient<IBackendConfigurationStatsService, BackendConfigurationStatsService>();
        services.AddTransient<IBackendConfigurationCalendarService, BackendConfigurationCalendarService>();
        services.AddTransient<IBackendConfigurationCaseService, BackendConfigurationCaseService>();
        services.AddTransient<IBackendConfigurationTagsService, BackendConfigurationTagsService>();
        services.AddTransient<Services.BackendConfigurationWorkerTagsService.IBackendConfigurationWorkerTagsService,
            Services.BackendConfigurationWorkerTagsService.BackendConfigurationWorkerTagsService>();
        services.AddSingleton<ITaskUpdateCompletionService, TaskUpdateCompletionService>();
        services.AddTransient<WorkorderCaseGroupIdBackfillService>();
        services.AddTransient<CalendarConfigurationBackfillService>();
        services.AddTransient<Services.CalendarMonthlyReanchorRepair.ICalendarMonthlyReanchorRepairService,
            Services.CalendarMonthlyReanchorRepair.CalendarMonthlyReanchorRepairService>();
        services.AddTransient<Services.CalendarWeeklyReanchorRepair.ICalendarWeeklyReanchorRepairService,
            Services.CalendarWeeklyReanchorRepair.CalendarWeeklyReanchorRepairService>();
        services.AddTransient<Services.TaskListActiveWithoutPlanningRepair.ITaskListActiveWithoutPlanningRepairService,
            Services.TaskListActiveWithoutPlanningRepair.TaskListActiveWithoutPlanningRepairService>();
        services.AddTransient<Services.RemovedSiteAssignmentCleanup.IRemovedSiteAssignmentCleanupService,
            Services.RemovedSiteAssignmentCleanup.RemovedSiteAssignmentCleanupService>();
        services.AddTransient<Services.NotificationLog.INotificationLogService,
            Services.NotificationLog.NotificationLogService>();
        services.AddTransient<Services.CalendarOrphanComplianceRepair.ICalendarOrphanComplianceRepairService,
            Services.CalendarOrphanComplianceRepair.CalendarOrphanComplianceRepairService>();
        services.AddTransient<Services.ComplianceSiblingCaseRepair.IComplianceSiblingCaseRepairService,
            Services.ComplianceSiblingCaseRepair.ComplianceSiblingCaseRepairService>();
        services.AddTransient<Services.DuplicatePlanningSiteRepair.IDuplicatePlanningSiteRepairService,
            Services.DuplicatePlanningSiteRepair.DuplicatePlanningSiteRepairService>();
        services.AddTransient<AreaRulePlanningTagPurgeService>();
        services.AddTransient<SecurityGroupBackfillService>();
        services.AddTransient<LederLegacyConversionService>();
        services.AddTransient<Services.LegacyChemicalCleanupService.ILegacyChemicalSdkOperations,
            Services.LegacyChemicalCleanupService.LegacyChemicalSdkOperations>();
        services.AddTransient<Services.LegacyChemicalCleanupService.LegacyChemicalCleanupService>();
        services.AddTransient<IComplianceModuleSwitchService, ComplianceModuleSwitchService>();
        services.AddScoped<Controllers.ComplianceModuleFilter>();
        services.AddScoped<Services.ComplianceTemplates.ITemplateTranslationFiller, Services.ComplianceTemplates.TemplateTranslationFiller>();
        services.AddTransient<Services.ComplianceTemplates.IComplianceFormWriter, Services.ComplianceTemplates.ComplianceFormWriter>();
        services.AddTransient<Services.ComplianceTemplates.IComplianceFolderService, Services.ComplianceTemplates.ComplianceFolderService>();
        services.AddTransient<Services.ComplianceTemplates.IComplianceTemplateService, Services.ComplianceTemplates.ComplianceTemplateService>();
        services.AddTransient<Services.ComplianceTemplates.IComplianceTemplateTranslationService, Services.ComplianceTemplates.ComplianceTemplateTranslationService>();
        services.AddTransient<IComplianceModuleActivationStep, Services.ComplianceTemplates.ComplianceTagActivationStep>();
        services.AddSingleton<Services.ComplianceTemplates.LockedTemplates.ILockedTemplateSource, Services.ComplianceTemplates.LockedTemplates.EmbeddedLockedTemplateSource>();
        services.AddTransient<Services.ComplianceTemplates.LockedTemplates.LockedTemplatePublisher>();
        services.AddTransient<IComplianceModuleActivationStep, Services.ComplianceTemplates.LockedTemplates.LockedTemplateActivationStep>();
        services.AddSingleton<Services.ComplianceControlSets.LockedSets.ILockedSetSource, Services.ComplianceControlSets.LockedSets.EmbeddedLockedSetSource>();
        services.AddTransient<Services.ComplianceControlSets.LockedSets.LockedSetPublisher>();
        services.AddTransient<IComplianceModuleActivationStep, Services.ComplianceControlSets.LockedSets.LockedSetActivationStep>();
        // Shared places per property (p3s2).
        services.AddTransient<Services.ComplianceLocations.IComplianceLocationService, Services.ComplianceLocations.ComplianceLocationService>();
        // Shared areas in every module (p6s1): "Områder" and Halebid's guard on the areas it points at.
        Services.SharedAreas.SharedAreasRegistrations.Add(services);
        // Egenkontrol › Program › Miljøtilsyn (E3): the property list, step 1 and the tanks, on the shared areas.
        Services.ComplianceMiljoetilsyn.MiljoetilsynRegistrations.Add(services);
        // Area types (Compliance part 6): the customer's list of types, with default modules, colour and "Afslut".
        Services.SharedAreas.AreaTypesRegistrations.Add(services);
        // Opsætning's "Godkend og overfør" (N3): writes through the shared areas and the area types above.
        Services.SharedAreas.AreaMatrixApplyRegistrations.Add(services);
        // "Compliance (ny)" › "Medarbejdere" (R9): saves go through the shared device-user calls, then the worker profile.
        Services.ComplianceWorkers.ComplianceWorkersRegistrations.Add(services);
        // "Compliance (ny)" › "Ejendomme" (R7): the overview and Ny/Redigér ejendom on the shared property helpers.
        Services.ComplianceProperties.CompliancePropertiesRegistrations.Add(services);
        // "Compliance (ny)" › "Grupper" (R11): groups on SDK tags plus WorkerGroupSetting, Miljøteam on first use.
        services.AddTransient<Services.ComplianceWorkerGroups.ComplianceWorkerGroupsService>();
        // Clean-up of controls when a property is deleted (p3s7); the properties service takes it as an optional parameter.
        services.AddTransient<Services.ComplianceCleanup.IControlCleanupService, Services.ComplianceCleanup.ControlCleanupService>();
        // Compliance part 3, p3s1: control sets, and draft and publish (the draft service takes the template service
        // itself, for its save path without the live-control check).
        services.AddTransient<Services.ComplianceTemplates.ComplianceTemplateService>();
        services.AddTransient<Services.ComplianceControlSets.IComplianceControlSetService, Services.ComplianceControlSets.ComplianceControlSetService>();
        services.AddTransient<Services.ComplianceControlSets.IComplianceTemplateDraftService, Services.ComplianceControlSets.ComplianceTemplateDraftService>();
        // E5: the "Ny version N af Miljøtilsyn" banner on Egenkontrol › Program and its dismissal.
        services.AddTransient<Services.ComplianceMiljoetilsyn.IMiljoetilsynVersionService, Services.ComplianceMiljoetilsyn.MiljoetilsynVersionService>();
        // p3s3: rollouts of a control set to properties, one request per property.
        Services.ComplianceRollouts.ComplianceRolloutRegistrations.Add(services);
        // p3s5: a property's own points.
        Services.ComplianceOwnPoints.ComplianceOwnPointsRegistrations.Add(services);
        // p3s6: the "Planlægning" tab, and its close as the shared places' CloseLinksAtLocation.
        Services.CompliancePlanning.CompliancePlanningRegistrations.Add(services);
        // p4s1/p4s2: answer rules and follow-ups (the SOP of a ShowPdf field, ...).
        Services.ControlRules.ControlRulesRegistrations.Add(services);
        // L3: Program's logbooks and the app's logbook entries (LogbookGrpc), behind the logbook switch.
        services.AddScoped<Controllers.LogbooksFilter>();
        services.AddTransient<Services.ComplianceLogbooks.ILogbookPlacementService, Services.ComplianceLogbooks.LogbookPlacementService>();
        services.AddTransient<Services.ComplianceLogbooks.ILogbookWorkerAccess, Services.ComplianceLogbooks.LogbookWorkerAccess>();
        services.AddTransient<Services.ComplianceLogbooks.LogbookEntryService>();
        // L5: the logbook packs on Status and the logbook reports of Rapporter.
        services.AddTransient<Services.ComplianceLogbooks.ILogbookStatusReader, Services.ComplianceLogbooks.LogbookStatusReader>();
        services.AddTransient<Services.ComplianceReports.ILogbookReportService, Services.ComplianceReports.LogbookReportService>();
        // p4s3: the "Status" tab.
        services.AddTransient<Services.ComplianceStatus.IComplianceStatusService>(
            Services.ComplianceStatus.ComplianceStatusService.Create);
        // p4s4: "Udfør fra kontoret".
        services.AddTransient<Services.ComplianceOfficeRegistration.IComplianceOfficeRegistrationService,
            Services.ComplianceOfficeRegistration.ComplianceOfficeRegistrationService>();
        // 4c: control reports per CHR. The report service behind its internal round-read interface, the set's controls
        // as the Status tab reads them, and the report reader.
        services.AddTransient<Services.BackendConfigurationComplianceReportService.IControlRoundReader>(sp =>
            (Services.BackendConfigurationComplianceReportService.BackendConfigurationComplianceReportService)sp
                .GetRequiredService<Services.BackendConfigurationComplianceReportService.IBackendConfigurationComplianceReportService>());
        services.AddTransient<Services.ComplianceStatus.IControlScopeReader, Services.ComplianceStatus.ControlScopeReader>();
        services.AddTransient<Services.ComplianceReports.IControlReportReader, Services.ComplianceReports.ControlReportReader>();
        // The soffice seam (a test registers its fake first, and TryAdd keeps it), the renderer and the tab's service.
        services.TryAddSingleton<Services.ComplianceReports.IControlReportPdfConverter,
            Services.ComplianceReports.ControlReportPdfConverter>();
        services.AddTransient<Services.ComplianceReports.IControlReportRenderer, Services.ComplianceReports.ControlReportRenderer>();
        services.AddTransient<Services.ComplianceReports.IControlReportService, Services.ComplianceReports.ControlReportService>();
        // p4s6: reports saved to the archive.
        services.AddTransient<Services.ComplianceReports.ISavedControlReportService,
            Services.ComplianceReports.SavedControlReportService>();
        // p5s1: the shared calendar's reader.
        Services.ComplianceSharedCalendar.SharedCalendarRegistrations.Add(services);
        services.AddTransient<IExcelService, ExcelService>();
        services.AddTransient<IWordService, WordService>();
        services.AddTransient<IGoogleDriveAuthService, GoogleDriveAuthService>();
        services.AddTransient<IGoogleDriveFileService, GoogleDriveFileService>();
        // PR-7 change processor — consumed by /notify (fire-and-forget) and
        // by the daily reconcile cron in eform-service-backendconfiguration-plugin.
        services.AddTransient<IGoogleDriveChangeProcessor, GoogleDriveChangeProcessor>();
        // Typed HttpClient for the Microting OAuth proxy. BaseAddress is
        // configured from IOptions at construction time so the typed
        // client never needs to know about appsettings directly.
        services.AddHttpClient<IOAuthProxyClient, OAuthProxyClient>((sp, http) =>
        {
            var opts = sp.GetRequiredService<IOptions<GoogleDriveOptions>>().Value;
            if (!string.IsNullOrEmpty(opts.MicrotingOAuthProxyUrl))
            {
                http.BaseAddress = new Uri(opts.MicrotingOAuthProxyUrl);
            }
        });
        // Used by the GoogleDriveFileService to talk to Drive directly
        // (separate from the proxy client). Named so the file service can
        // grab a fresh, header-clean instance without polluting other
        // typed clients.
        services.AddHttpClient(nameof(GoogleDriveFileService));
        // ASP.NET Data Protection backs the gd_nonce cookie used in the
        // OAuth flow's CSRF defence (see GoogleDriveController).
        services.AddDataProtection();
        // GoogleDriveAuthService caches access tokens in IMemoryCache to
        // avoid hitting /refresh on every Drive call. The host already
        // wires AddMemoryCache via the ASP.NET defaults but we register
        // explicitly so the plugin works even if a future host change
        // removes the implicit registration.
        services.AddMemoryCache();
        services.AddControllers();
        SeedEForms(services).GetAwaiter().GetResult();
        // QuestPDF licence: LicenseType.Community, set once in AddChemicalReporting.
    }

    public void AddPluginConfig(IConfigurationBuilder builder, string connectionString)
    {
        var seedData = new BackendConfigurationSeedData();
        var contextFactory = new BackendConfigurationPnContextFactory();
        builder.AddPluginConfiguration(
            connectionString,
            seedData,
            contextFactory);
    }

    public void ConfigureOptionsServices(
        IServiceCollection services,
        IConfiguration configuration)
    {
        services.ConfigurePluginDbOptions<BackendConfigurationBaseSettings>(
            configuration.GetSection("BackendConfigurationSettings"));

        // Google Drive integration. ValidateDataAnnotations covers the
        // required-string contract today; we don't want a hard ValidateOnStart
        // because not every deployment opts into the integration yet — when
        // the section is absent the proxy URL is empty and the controller
        // surfaces a "not configured" message instead of preventing boot.
        services.AddOptions<Infrastructure.Models.Settings.GoogleDriveOptions>()
            .Bind(configuration.GetSection("GoogleDrive"))
            .ValidateDataAnnotations();

        services.AddOptions<Infrastructure.Models.Settings.InboundMailHubOptions>()
            .Bind(configuration.GetSection("InboundMailHub"));

        services.AddChemicalBaseOptions(configuration);
    }

    private static async Task SeedEForms(IServiceCollection services)
    {
        var serviceProvider = services.BuildServiceProvider();

        var core = await serviceProvider.GetRequiredService<IEFormCoreService>().GetCore().ConfigureAwait(false);
        var eforms = BackendConfigurationSeedEforms.GetForms();
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        var orgFields = await sdkDbContext.Fields.Where(x => x.OriginalId == "376935").ToListAsync();

        var englishLanguage = await sdkDbContext.Languages.FirstOrDefaultAsync(x => x.LanguageCode == "en-US");
        var germanLanguage = await sdkDbContext.Languages.FirstOrDefaultAsync(x => x.LanguageCode == "de-DE");

        foreach (var orgField in orgFields)
        {
            var englishFt = await sdkDbContext.FieldTranslations.FirstOrDefaultAsync(x =>
                x.FieldId == orgField.Id && x.LanguageId == englishLanguage.Id);

            if (englishFt == null)
            {
                var fieldTranslation = new FieldTranslation
                {
                    FieldId = orgField.Id,
                    LanguageId = englishLanguage.Id,
                    Text = "Priority",
                    Description = ""
                };
                await fieldTranslation.Create(sdkDbContext);
            }

            var germanFt = await sdkDbContext.FieldTranslations.FirstOrDefaultAsync(x =>
                x.FieldId == orgField.Id && x.LanguageId == germanLanguage.Id);

            if (germanFt == null)
            {
                var fieldTranslation = new FieldTranslation
                {
                    FieldId = orgField.Id,
                    LanguageId = germanLanguage.Id,
                    Text = "Priorität",
                    Description = ""
                };
                await fieldTranslation.Create(sdkDbContext);
            }

        }


        var backendConfigurationPnDbContext = serviceProvider.GetRequiredService<BackendConfigurationPnDbContext>();
        var itemsPlanningContext = serviceProvider.GetRequiredService<ItemsPlanningPnDbContext>();
        var timePlanningPnDbContext = serviceProvider.GetRequiredService<TimePlanningPnDbContext>();
        // var caseTemplateContext = serviceProvider.GetRequiredService<CaseTemplatePnDbContext>();
        // seed eforms
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var (eformName, eform) in eforms)
        {
            try
            {
                var resourceStream =
                    assembly.GetManifestResourceStream($"BackendConfiguration.Pn.Resources.eForms.{eformName}.xml");

                if (eformName == "00. Info boks")
                {
                    Console.WriteLine("weffw");
                }
                if (resourceStream == null)
                {
                    Console.WriteLine(eformName);
                }
                else
                {
                    List<string> hiddenIds =
                    [
                        "1412",
                        "142663new2",
                        "142664new2",
                    ];
                    string contents;
                    using (var sr = new StreamReader(resourceStream))
                    {
                        contents = await sr.ReadToEndAsync().ConfigureAwait(false);
                    }

                    switch (eformName)
                    {
                        case "05. Halebid og risikovurdering":
                            contents = contents.Replace("SOURCE_REPLACE_ME", "123");
                            break;
                    }

                    var newTemplate = await core.TemplateFromXml(contents).ConfigureAwait(false);
                    if (!await sdkDbContext.CheckLists
                            .AnyAsync(x => x.OriginalId == newTemplate.OriginalId
                                           && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants
                                               .WorkflowStates.Removed).ConfigureAwait(false))
                    {
                        var clId = await core.TemplateCreate(newTemplate).ConfigureAwait(false);
                        var cl = await sdkDbContext.CheckLists.SingleAsync(x => x.Id == clId).ConfigureAwait(false);
                        cl.IsHidden = hiddenIds.Contains(cl.OriginalId);
                        cl.IsLocked = true;
                        cl.IsEditable = false;
                        cl.ReportH1 = eform[0];
                        cl.ReportH2 = eform[1];
                        cl.ReportH3 = eform.Count == 3 ? eform[2] : "";
                        cl.ReportH4 = eform.Count == 4 ? eform[3] : "";
                        cl.IsDoneAtEditable = true;
                        cl.QuickSyncEnabled = 1;
                        await cl.Update(sdkDbContext).ConfigureAwait(false);
                        var subCl = await sdkDbContext.CheckLists.SingleAsync(x => x.ParentId == cl.Id)
                            .ConfigureAwait(false);
                        subCl.QuickSyncEnabled = 1;
                        await subCl.Update(sdkDbContext).ConfigureAwait(false);
                    }
                    else
                    {
                        try
                        {
                            var cl = await sdkDbContext.CheckLists.SingleAsync(x =>
                                x.OriginalId == newTemplate.OriginalId && x.ParentId == null &&
                                x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates
                                    .Removed).ConfigureAwait(false);
                            cl.IsHidden = hiddenIds.Contains(cl.OriginalId);
                            cl.IsLocked = true;
                            cl.IsEditable = false;
                            cl.ReportH1 = eform[0];
                            cl.ReportH2 = eform[1];
                            cl.ReportH3 = eform.Count == 3 ? eform[2] : "";
                            cl.ReportH4 = eform.Count == 4 ? eform[3] : "";
                            cl.IsDoneAtEditable = true;
                            cl.QuickSyncEnabled = 1;
                            await cl.Update(sdkDbContext).ConfigureAwait(false);
                            var subCl = await sdkDbContext.CheckLists.SingleAsync(x => x.ParentId == cl.Id)
                                .ConfigureAwait(false);
                            subCl.QuickSyncEnabled = 1;
                            await subCl.Update(sdkDbContext).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine(ex.Message);
                        }
                    }

                    foreach (var hiddenId in hiddenIds)
                    {
                        var hiddenCls = await sdkDbContext.CheckLists.Where(x =>
                            x.OriginalId == hiddenId && x.IsHidden == false).ToListAsync();
                        foreach (var hiddenCl in hiddenCls)
                        {
                            if (hiddenCl != null)
                            {
                                hiddenCl.IsHidden = true;
                                await hiddenCl.Update(sdkDbContext).ConfigureAwait(false);
                            }
                        }
                    }

                    var clsToHide = new List<string>
                    {
                        "eform-angular-work-orders-plugin-tasklist",
                        "eform-angular-work-orders-plugin-newtask"
                    };

                    foreach (var hiddenId in clsToHide)
                    {
                        var hiddenClts = await sdkDbContext.CheckListTranslations.Where(x =>
                            x.Text == hiddenId ).ToListAsync();
                        foreach (var hiddenCl in hiddenClts)
                        {
                            var cl = await sdkDbContext.CheckLists.FirstOrDefaultAsync(x => x.Id == hiddenCl.CheckListId);
                            if (cl != null)
                            {
                                cl.IsHidden = true;
                                await cl.Update(sdkDbContext).ConfigureAwait(false);
                            }
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                Console.WriteLine(exception.Message);
            }
        }

        // seed "Exceeded tasks" folder translations
        var translations = new List<KeyValuePair<string, string>> {
            new("da", "00. Overskredne opgaver"),
            new("en-US", "00. Overdue tasks"),
            new("de-DE", "00. Überschrittene Aufgaben"),
            new("uk-UA", "00. Завдання, що прострочені"),
            new("pl-PL", "00. Zaległe zadania"),
            new("no-NO", "00. Forfalte oppgaver"),
            new("sv-SE", "00. Försenade uppgifter"),
            new("es-ES", "00. Tareas vencidas"),
            new("fr-FR", "00. Tâches dépassées"),
            new("it-IT", "00. Compiti superati"),
            new("nl-NL", "00. Overschreden taken"),
            new("pt-BR", "00. Tarefas excedidas"),
            new("pt-PT", "00. Tarefas excedidas"),
            new("fi-FI", "00. Ylitetyt tehtävät"),
            new("tr-TR", "00. Aşılan görevler"),
            new("et-ET", "00. Ületatud ülesanded"),
            new("lv-LV", "00. Pārsniegtie uzdevumi"),
            new("lt-LT", "00. Viršyti uždaviniai"),
            new("ro-RO", "00. Sarcini depășite"),
            new("bg-BG", "00. Превишени задачи"),
            new("sk-SK", "00. Prekročené úlohy"),
            new("sl-SL", "00. Presežene naloge"),
            new("is-IS", "00. Yfirskredin verkefni"),
            new("cs-CZ", "00. Překročené úkoly"),
            new("hr-HR", "00. Prekoračeni zad")
        };

        var sdkLanguages = await sdkDbContext.Languages.ToListAsync();
        // create a List of CommonTranslationsModel for each language
        var commonTranslations = new List<CommonTranslationsModel>();
        foreach (var translation in translations)
        {
            var language = sdkLanguages.FirstOrDefault(x => x.LanguageCode == translation.Key);
            if (language != null)
            {
                commonTranslations.Add(new CommonTranslationsModel
                {
                    Name = translation.Value,
                    LanguageId = language.Id,
                    Description = "",
                });
            }
        }

        var currentProperties = await backendConfigurationPnDbContext.Properties
            .Where(x => x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .ToListAsync().ConfigureAwait(false);

        foreach (var property in currentProperties)
        {
            try
            {
                // loop over each property and find the property.FolderId and see if it has any subfolders with the name "Exceeded tasks" if not create it calling core.FolderCreate with the parentId set to the property.FolderId
                var folder = await sdkDbContext.Folders.FirstOrDefaultAsync(x => x.Id == property.FolderId);
                if (folder != null)
                {
                    if (!folder.IsLocked)
                    {
                        folder.IsLocked = true;
                        folder.ManagedByPlugin = true;
                        folder.IsEditable = false;
                        await folder.Update(sdkDbContext).ConfigureAwait(false);
                    }

                    // join the table Folder with the FolderTranslations to find the "Exceeded tasks" folder with the parentId set to the property.FolderId
                    var folderAndFolderTranslation = await sdkDbContext.Folders
                        .Join(sdkDbContext.FolderTranslations,
                            lookupFolder => lookupFolder.Id,
                            folderTranslation => folderTranslation.FolderId,
                            (lookupFolder, folderTranslation) => new {lookupFolder, folderTranslation})
                        .Where(x => x.lookupFolder.ParentId == folder.Id &&
                                    x.folderTranslation.Name == "00. Overdue tasks")
                        .FirstOrDefaultAsync();
                    if (folderAndFolderTranslation == null) // if the folder does not exist create it
                    {
                        var folderId = await core.FolderCreate(commonTranslations, folder.Id).ConfigureAwait(false);
                        var newFolder = await sdkDbContext.Folders.FirstAsync(x => x.Id == folderId);
                        newFolder.IsLocked = true;
                        newFolder.ManagedByPlugin = true;
                        newFolder.IsEditable = false;
                        await newFolder.Update(sdkDbContext).ConfigureAwait(false);
                    }
                    else
                    {
                        var existingFolder = folderAndFolderTranslation.lookupFolder;
                        if (!existingFolder.IsLocked || !existingFolder.ManagedByPlugin || existingFolder.IsEditable ||
                            !existingFolder.ChildrenProhibited)
                        {
                            existingFolder.IsLocked = true;
                            existingFolder.ManagedByPlugin = true;
                            existingFolder.IsEditable = false;
                            existingFolder.ChildrenProhibited = true;
                            await existingFolder.Update(sdkDbContext).ConfigureAwait(false);
                        }
                    }

                    var folderForNewTasks = await sdkDbContext.Folders
                        .FirstOrDefaultAsync(x => x.Id == property.FolderIdForNewTasks);
                    folderForNewTasks.IsLocked = true;
                    folderForNewTasks.ManagedByPlugin = true;
                    folderForNewTasks.IsEditable = false;
                    folderForNewTasks.ChildrenProhibited = true;
                    await folderForNewTasks.Update(sdkDbContext).ConfigureAwait(false);

                    var folderForCompletedTasks = await sdkDbContext.Folders
                        .FirstOrDefaultAsync(x => x.Id == property.FolderIdForCompletedTasks);
                    folderForCompletedTasks.IsLocked = true;
                    folderForCompletedTasks.ManagedByPlugin = true;
                    folderForCompletedTasks.IsEditable = false;
                    folderForNewTasks.ChildrenProhibited = true;
                    await folderForCompletedTasks.Update(sdkDbContext).ConfigureAwait(false);

                    var folderForOngoingTasks = await sdkDbContext.Folders
                        .FirstOrDefaultAsync(x => x.Id == property.FolderIdForOngoingTasks);
                    folderForOngoingTasks.IsLocked = true;
                    folderForOngoingTasks.ManagedByPlugin = true;
                    folderForOngoingTasks.IsEditable = false;
                    folderForNewTasks.ChildrenProhibited = true;
                    await folderForOngoingTasks.Update(sdkDbContext).ConfigureAwait(false);
                }

                var itemPlanningTag =
                    await itemsPlanningContext.PlanningTags.FirstAsync(x => x.Id == property.ItemPlanningTagId);
                if (!itemPlanningTag.IsLocked)
                {
                    itemPlanningTag.IsLocked = true;
                    await itemPlanningTag.Update(itemsPlanningContext).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.Message);
                SentrySdk.CaptureException(ex);
            }

            var compliancesForProperty = await backendConfigurationPnDbContext.Compliances
                .Where(x => x.PropertyId == property.Id)
                .Where(x => x.PlanningCaseSiteId == 0)
                .Where(x => x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
                .ToListAsync();

            foreach (var complianceForProperty in compliancesForProperty)
            {
                var planningCaseSite =
                    await itemsPlanningContext.PlanningCaseSites.FirstOrDefaultAsync(x =>
                        x.MicrotingSdkCaseId == complianceForProperty.MicrotingSdkCaseId);
                if (planningCaseSite != null)
                {
                    complianceForProperty.PlanningCaseSiteId = planningCaseSite.PlanningCaseId;
                    await complianceForProperty.Update(backendConfigurationPnDbContext).ConfigureAwait(false);
                }
            }
        }

        var parentFolderTranslations =
            await sdkDbContext.Folders
                // .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Include(x => x.FolderTranslations)
                .Where(x => x.ParentId == null)
                .AsNoTracking()
                .Where(x =>
                    x.FolderTranslations.Any(y => y.Name == "00.03 Andres opgaver")).ToListAsync();
        foreach (var parentFolderTranslation in parentFolderTranslations)
        {
            var folder = await sdkDbContext.Folders
                .FirstAsync(x => x.ParentId == parentFolderTranslation.Id);
            if (!folder.IsLocked || !folder.ManagedByPlugin || !folder.IsEditable)
            {
                folder.IsLocked = true;
                folder.ManagedByPlugin = true;
                folder.IsEditable = false;
                await folder.Update(sdkDbContext).ConfigureAwait(false);
            }
        }

        parentFolderTranslations =
            await sdkDbContext.Folders
                // .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Include(x => x.FolderTranslations)
                .Where(x => x.ParentId == null)
                .AsNoTracking()
                .Where(x =>
                    x.FolderTranslations.Any(y => y.Name == "00.01 Mine hasteopgaver")).ToListAsync();
        foreach (var parentFolderTranslation in parentFolderTranslations)
        {
            var folder = await sdkDbContext.Folders
                .FirstAsync(x => x.ParentId == parentFolderTranslation.Id);
            if (!folder.IsLocked || !folder.ManagedByPlugin || !folder.IsEditable)
            {
                folder.IsLocked = true;
                folder.ManagedByPlugin = true;
                folder.IsEditable = false;
                await folder.Update(sdkDbContext).ConfigureAwait(false);
            }
        }

        var envTag = await itemsPlanningContext.PlanningTags.Where(x => x.Name == "Miljøtilsyn").FirstOrDefaultAsync();
        switch (envTag)
        {
            case {IsLocked: false}:
                envTag.IsLocked = true;
                await envTag.Update(itemsPlanningContext).ConfigureAwait(false);
                break;
            case null:
            {
                var newTag = new PlanningTag
                {
                    Name = "Miljøtilsyn",
                    IsLocked = true
                };
                await newTag.Create(itemsPlanningContext).ConfigureAwait(false);
                break;
            }
        }

        // Seed data hardcodes AreaTranslation.LanguageId as 1=da, 2=en-US, 3=de-DE, but the
        // SDK Languages table uses environment-specific auto-increment ids. Resolve the real
        // SDK language id by code so translations point at languages that actually exist.
        var sdkLanguagesForAreaSeed = await sdkDbContext.Languages.ToListAsync().ConfigureAwait(false);
        var seedLanguageIdToCode = new Dictionary<int, string> { { 1, "da" }, { 2, "en-US" }, { 3, "de-DE" } };
        var seedLanguageIdToSdkId = new Dictionary<int, int>();
        foreach (var (seedLanguageId, languageCode) in seedLanguageIdToCode)
        {
            var sdkLanguage = sdkLanguagesForAreaSeed.FirstOrDefault(x => x.LanguageCode == languageCode);
            if (sdkLanguage != null)
            {
                seedLanguageIdToSdkId[seedLanguageId] = sdkLanguage.Id;
            }
        }

        foreach (var newArea in BackendConfigurationSeedAreas.AreasSeed
                     .Where(newArea => !backendConfigurationPnDbContext.Areas.Any(x => x.Id == newArea.Id))
                     .Where(x => x.IsDisabled == false))
        {
            foreach (var translation in newArea.AreaTranslations)
            {
                if (seedLanguageIdToSdkId.TryGetValue(translation.LanguageId, out var sdkLanguageId))
                {
                    translation.LanguageId = sdkLanguageId;
                }
            }

            await newArea.Create(backendConfigurationPnDbContext).ConfigureAwait(false);
        }

        var brokenWorkorderCases = await backendConfigurationPnDbContext.WorkorderCases
            .Where(x => x.CaseStatusesEnum == CaseStatusesEnum.NewTask)
            .Where(x => x.WorkflowState !=
                        Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .Where(x => x.ParentWorkorderCaseId != null)
            .ToListAsync();

        foreach (var brokenWorkorderCase in brokenWorkorderCases)
        {
            brokenWorkorderCase.CaseStatusesEnum = CaseStatusesEnum.Awaiting;
            await brokenWorkorderCase.Update(backendConfigurationPnDbContext);
        }

        var timeRegistrationAssignedSites = await timePlanningPnDbContext.AssignedSites
            .Where(x => x.WorkflowState !=
                        Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var timeRegistrationAssignedSite in timeRegistrationAssignedSites)
        {
            var sdkWorker = await sdkDbContext.Sites
                .Join(sdkDbContext.SiteWorkers,
                    site => site.Id,
                    siteWorker => siteWorker.SiteId,
                    (site, siteWorker) => new {site, siteWorker})
                .Join(sdkDbContext.Workers,
                    combined => combined.siteWorker.WorkerId,
                    worker => worker.Id,
                    (combined, worker) => new {combined.site, combined.siteWorker, worker})
                .Where(x => x.site.MicrotingUid == timeRegistrationAssignedSite.SiteId)
                .Select(x => x.worker)
                .FirstOrDefaultAsync();
            if (sdkWorker != null)
            {
                var worker = await sdkDbContext.Workers.FirstAsync(x => x.Id == sdkWorker.Id).ConfigureAwait(false);
                worker.Resigned = timeRegistrationAssignedSite.Resigned;
                worker.ResignedAtDate = timeRegistrationAssignedSite.ResignedAtDate;
                await worker.Update(sdkDbContext).ConfigureAwait(false);
            }
        }
    }

    // Declared once, as <AssemblyMetadata Include="SentryDsn" /> in the csproj: the API host reads the
    // same assembly metadata to route this plugin's events to its own Sentry project.
    private static string SentryDsn =>
        typeof(EformBackendConfigurationPlugin).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == "SentryDsn")?.Value;

    public void ConfigureDbContext(IServiceCollection services, string connectionString)
    {
        if (!string.IsNullOrWhiteSpace(SentryDsn))
        {
            SentrySdk.Init(options =>
            {
                // A Sentry Data Source Name (DSN) is required.
                // See https://docs.sentry.io/product/sentry-basics/dsn-explainer/
                // You can set it in the SENTRY_DSN environment variable, or you can set it in code here.
                options.Dsn = SentryDsn;

                // When debug is enabled, the Sentry client will emit detailed debugging information to the console.
                // This might be helpful, or might interfere with the normal operation of your application.
                // We enable it here for demonstration purposes when first trying Sentry.
                // You shouldn't do this in your applications unless you're troubleshooting issues with Sentry.
                options.Debug = false;

                // This option is recommended. It enables Sentry's "Release Health" feature.
                options.AutoSessionTracking = true;

                // This option is recommended for client applications only. It ensures all threads use the same global scope.
                // If you're writing a background service of any kind, you should remove this.
                options.IsGlobalModeEnabled = true;
            });
        }

        string pattern = @"Database=(\d+)_eform-backend-configuration-plugin;";
        Match match = Regex.Match(connectionString!, pattern);

        if (match.Success)
        {
            string numberString = match.Groups[1].Value;
            int number = int.Parse(numberString);
            SentrySdk.ConfigureScope(scope =>
            {
                scope.SetTag("customerNo", number.ToString());
                Console.WriteLine("customerNo: " + number);
                scope.SetTag("osVersion", Environment.OSVersion.ToString());
                Console.WriteLine("osVersion: " + Environment.OSVersion);
                scope.SetTag("osArchitecture", RuntimeInformation.OSArchitecture.ToString());
                Console.WriteLine("osArchitecture: " + RuntimeInformation.OSArchitecture);
                scope.SetTag("osName", RuntimeInformation.OSDescription);
                Console.WriteLine("osName: " + RuntimeInformation.OSDescription);
            });
        }

        var itemsPlannigConnectionString = connectionString.Replace(
            "eform-backend-configuration-plugin",
            "eform-angular-items-planning-plugin");
        var timeRegistrationConnectionString = connectionString.Replace(
            "eform-backend-configuration-plugin",
            "eform-angular-time-planning-plugin");
        var chemicalBaseConnectionString = connectionString.Replace(
            "eform-backend-configuration-plugin",
            "chemical-base-plugin");
        var documentsConnectionString = connectionString.Replace(
            "eform-backend-configuration-plugin",
            "eform-angular-case-template-plugin");

        _connectionString = connectionString;
        // Push send log: one non-blocking writer shared by every sender (see NotificationSendLogging).
        services.AddSingleton(_ => Infrastructure.Helpers.NotificationSendLogging.CreateWriter(connectionString));
        // Still pooled, same options; the (sp, o) overload only adds the live-change
        // interceptors (singletons, so safe on pooled contexts whose options are built once).
        services.AddDbContextPool<BackendConfigurationPnDbContext>((sp, o) =>
            o.UseMySql(connectionString, new MariaDbServerVersion(
                ServerVersion.AutoDetect(connectionString)), mySqlOptionsAction: builder =>
            {
                builder.EnableRetryOnFailure();
                builder.MigrationsAssembly(PluginAssembly().FullName);
            }).AddLiveChangeInterceptors(sp));

        services.AddDbContextPool<ItemsPlanningPnDbContext>((sp, o) =>
            o.UseMySql(itemsPlannigConnectionString, new MariaDbServerVersion(
                ServerVersion.AutoDetect(itemsPlannigConnectionString)), mySqlOptionsAction: builder =>
            {
                builder.EnableRetryOnFailure();
                builder.MigrationsAssembly(PluginAssembly().FullName);
            }).AddLiveChangeInterceptors(sp));

        services.AddDbContextPool<TimePlanningPnDbContext>(o =>
            o.UseMySql(timeRegistrationConnectionString, new MariaDbServerVersion(
                ServerVersion.AutoDetect(timeRegistrationConnectionString)), mySqlOptionsAction: builder =>
            {
                builder.EnableRetryOnFailure();
                builder.MigrationsAssembly(PluginAssembly().FullName);
            }));

        services.AddDbContextPool<ChemicalsDbContext>(o =>
            o.UseMySql(chemicalBaseConnectionString, new MariaDbServerVersion(
                ServerVersion.AutoDetect(chemicalBaseConnectionString)), mySqlOptionsAction: builder =>
            {
                builder.EnableRetryOnFailure();
                builder.MigrationsAssembly(PluginAssembly().FullName);
            }));

        services.AddDbContextPool<CaseTemplatePnDbContext>(o =>
            o.UseMySql(documentsConnectionString, new MariaDbServerVersion(
                ServerVersion.AutoDetect(documentsConnectionString)), mySqlOptionsAction: builder =>
            {
                builder.EnableRetryOnFailure();
                builder.MigrationsAssembly(PluginAssembly().FullName);
            }));

        var chemicalsContextFactory = new ChemicalsContextFactory();
        var chemicalsDbContext = chemicalsContextFactory.CreateDbContext([chemicalBaseConnectionString]);
        var chemicalsHistoryRepo = chemicalsDbContext.GetService<IHistoryRepository>();
        if (!chemicalsHistoryRepo.Exists() || chemicalsDbContext.Database.GetPendingMigrations().Any())
        {
            chemicalsDbContext.Database.Migrate();
        }

        var caseTemplatePnContextFactory = new CaseTemplatePnContextFactory();
        var caseTemplateContext = caseTemplatePnContextFactory.CreateDbContext([documentsConnectionString]);
        var caseTemplateHistoryRepo = caseTemplateContext.GetService<IHistoryRepository>();
        if (!caseTemplateHistoryRepo.Exists() || caseTemplateContext.Database.GetPendingMigrations().Any())
        {
            caseTemplateContext.Database.Migrate();
        }

        var contextFactory = new BackendConfigurationPnContextFactory();
        var context = contextFactory.CreateDbContext([connectionString]);
        var historyRepo = context.GetService<IHistoryRepository>();
        if (!historyRepo.Exists() || context.Database.GetPendingMigrations().Any())
        {
            context.Database.Migrate();
        }

        // Seed database
        SeedDatabase(connectionString);

        //SeedEForms(services, connectionString);
    }

    public void Configure(IApplicationBuilder appBuilder)
    {
        var serviceProvider = appBuilder.ApplicationServices;

        // Ensure all pending migrations are applied before the backfill queries the schema
        var contextFactory = new BackendConfigurationPnContextFactory();
        using var migrationContext = contextFactory.CreateDbContext([_connectionString]);
        var migrationHistoryRepo = migrationContext.GetService<IHistoryRepository>();
        if (!migrationHistoryRepo.Exists() || migrationContext.Database.GetPendingMigrations().Any())
        {
            migrationContext.Database.Migrate();
        }

        using var scope = serviceProvider.CreateScope();
        // The startup repairs run without a request: batch their live changes and send them once below.
        using var startupLiveChanges = LiveChangeScope.Begin(scope.ServiceProvider);
        var backfillService = scope.ServiceProvider.GetRequiredService<WorkorderCaseGroupIdBackfillService>();
        backfillService.RunIfNeededAsync().GetAwaiter().GetResult();

        var calendarBackfill = scope.ServiceProvider
            .GetRequiredService<CalendarConfigurationBackfillService>();
        calendarBackfill.RunIfNeededAsync().GetAwaiter().GetResult();

        // One-time clearing of the AreaRulePlanningTag rows left behind by tag
        // deletions performed before the purge existed. ItemsPlanningTagsService
        // has no BackendConfigurationPnDbContext and so could never remove them.
        // Gated on its own PluginConfigurationValues marker, so every boot after
        // the first costs one SELECT against that tiny table. Wrapped because this
        // hook blocks startup synchronously: a purge failure must not stop the
        // plugin from loading.
        try
        {
            var tagPurge = scope.ServiceProvider
                .GetRequiredService<AreaRulePlanningTagPurgeService>();
            tagPurge.RunIfNeededAsync().GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            Console.WriteLine($"AreaRulePlanningTagPurge failed at startup: {e}");
        }

        // One-time sweep bringing existing users up to the "none unless another
        // group" rule and clearing the retired hardcoded password. Gated on its own
        // PluginConfigurationValues marker. Wrapped because this hook blocks startup
        // synchronously: a backfill failure must not stop the plugin from loading.
        try
        {
            var securityGroupBackfill = scope.ServiceProvider
                .GetRequiredService<SecurityGroupBackfillService>();
            securityGroupBackfill.RunIfNeededAsync().GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            Console.WriteLine($"SecurityGroupBackfill failed at startup: {e}");
        }

        // D-L19: per-login Leder rows written before the per-worker key move to their workers' sites. Self-narrowing,
        // so every later boot costs one indexed SELECT. Wrapped: a failure must not stop the plugin from loading; the
        // legacy rows stay inert meanwhile (the Leder check reads sites only) and the next boot tries again.
        try
        {
            var lederLegacyConversion = scope.ServiceProvider
                .GetRequiredService<LederLegacyConversionService>();
            var converted = lederLegacyConversion.RunAsync().GetAwaiter().GetResult();
            if (converted > 0)
            {
                Console.WriteLine($"LederLegacyConversion handled {converted} legacy row(s)");
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"LederLegacyConversion failed at startup: {e}");
            SentrySdk.CaptureException(e);
        }

        // One-time switch-on of adhoc visible push (D3): both flags written true once per tenant, overwriting a stored
        // "false". Marker-gated, so a later manual off sticks. Not behind AdhocLiveSyncEnabled. Never throws.
        ApplyAdhocPushDefaultsAtStartup(scope.ServiceProvider);

        // Microting's locked compliance templates, published or brought up to the shipped version. With the module off
        // (every tenant but the pilot) this is one flag read and nothing else. Wrapped: a failure must not stop the
        // plugin from loading; the next boot, or the next switch-on, finishes the work.
        PublishLockedTemplatesAtStartup(scope.ServiceProvider);

        // Microting's locked control sets, after the templates they name. Off: one flag read. Wrapped like the step above.
        PublishLockedSetsAtStartup(scope.ServiceProvider);

        // One-off removal of the legacy eForm chemical flow's folders, cases and
        // entity lists (flutter-chemistry spec §12). In the background: every
        // CaseDelete/EntityGroupDelete is a cloud round-trip, and startup must not
        // wait for them. Its own scope, because the startup scope above is disposed
        // when Configure returns. The marker is written after the first completed
        // pass; a later boot re-runs the pass only while legacy leftovers are still
        // live, at most five passes in all (then one warning, manual follow-up).
        // A pass that aborts outright, e.g. on a database error, counts against the cap.
        _ = Task.Run(async () =>
        {
            using var cleanupScope = serviceProvider.CreateScope();
            try
            {
                await cleanupScope.ServiceProvider
                    .GetRequiredService<Services.LegacyChemicalCleanupService.LegacyChemicalCleanupService>()
                    .RunIfNeededAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Console.WriteLine($"LegacyChemicalCleanup failed: {e}");
                SentrySdk.CaptureException(e);
            }
        });

        // Finishes the controls' clean-up of deleted properties that still have live rows. In the background with its own
        // scope, as the step above: its task deletes are cloud round-trips.
        _ = Task.Run(async () =>
        {
            using var sweepScope = serviceProvider.CreateScope();
            try
            {
                var swept = await sweepScope.ServiceProvider
                    .GetRequiredService<Services.ComplianceCleanup.IControlCleanupService>()
                    .SweepRemovedPropertiesAsync().ConfigureAwait(false);
                if (swept > 0)
                {
                    Console.WriteLine($"ControlCleanup swept deleted properties: {swept}");
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"ControlCleanup sweep failed: {e}");
                SentrySdk.CaptureException(e);
            }
        });

        appBuilder.UseEndpoints(endpoints =>
        {
            endpoints.MapGrpcService<Services.GrpcServices.CalendarGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.PropertiesGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.TemplatesGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.CompliancesGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.DocumentsGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.EventsGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.AdhocGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.SettingsGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.ChemicalsGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.TailBiteGrpcService>();
            endpoints.MapGrpcService<Services.GrpcServices.LogbookGrpcService>();
            endpoints.MapBackendConfigurationLiveHub();
        });
    }

    /// <summary>The startup step of <see cref="Services.BackendConfigurationAdhocService.Notifications.AdhocPushDefaults"/>.</summary>
    internal static void ApplyAdhocPushDefaultsAtStartup(IServiceProvider services)
    {
        try
        {
            var db = services.GetRequiredService<BackendConfigurationPnDbContext>();
            var time = services.GetRequiredService<TimeProvider>();
            if (Services.BackendConfigurationAdhocService.Notifications.AdhocPushDefaults
                    .RunIfNeededAsync(db, time).GetAwaiter().GetResult())
            {
                Console.WriteLine("AdhocPushDefaults applied");
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"AdhocPushDefaults failed at startup: {e}");
            SentrySdk.CaptureException(e);
        }
    }

    /// <summary>The startup step of <see cref="Services.ComplianceTemplates.LockedTemplates.LockedTemplatePublisher"/>.</summary>
    internal static void PublishLockedTemplatesAtStartup(IServiceProvider services)
    {
        try
        {
            // Timed: a release that ships new templates publishes them here, on the startup thread, once.
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var result = services.GetRequiredService<Services.ComplianceTemplates.LockedTemplates.LockedTemplatePublisher>()
                .PublishAsync().GetAwaiter().GetResult();
            if (result.Created + result.Updated + result.Revived > 0)
            {
                Console.WriteLine($"LockedTemplatePublisher: {result} in {stopwatch.ElapsedMilliseconds} ms");
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"LockedTemplatePublisher failed at startup: {e}");
            SentrySdk.CaptureException(e);
        }
    }

    /// <summary>The startup step of <see cref="Services.ComplianceControlSets.LockedSets.LockedSetPublisher"/>.</summary>
    internal static void PublishLockedSetsAtStartup(IServiceProvider services)
    {
        try
        {
            var result = services.GetRequiredService<Services.ComplianceControlSets.LockedSets.LockedSetPublisher>()
                .PublishAsync().GetAwaiter().GetResult();
            if (result.Created + result.Updated > 0 || result.MissingTemplateKeys.Count > 0)
            {
                Console.WriteLine($"LockedSetPublisher: {result}");
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"LockedSetPublisher failed at startup: {e}");
            SentrySdk.CaptureException(e);
        }
    }

    /// <summary>
    /// The plugin's menu. The compliance module's entry is listed only while the module is on for this tenant, read
    /// through <paramref name="serviceProvider"/>; no provider, or any failure to read the switch, counts as off. With
    /// it off the list is the one every tenant had before the module, so neither the startup menu sync nor the
    /// host's template pass adds a row.
    /// </summary>
    public List<PluginMenuItemModel> GetNavigationMenu(IServiceProvider serviceProvider)
    {
        if (serviceProvider == null)
        {
            return BuildNavigationMenu(false);
        }

        IServiceScope scope = null;
        try
        {
            return BuildNavigationMenu(IsComplianceModuleOn(() =>
                (scope = serviceProvider.CreateScope()).ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>()));
        }
        finally
        {
            scope?.Dispose();
        }
    }

    /// <summary>
    /// Reads the compliance module switch through the context <paramref name="context"/> returns, with a safe
    /// default: any exception (resolving the context included) counts as off, because a menu that fails to build
    /// would take the whole plugin menu down.
    /// </summary>
    internal static bool IsComplianceModuleOn(Func<BackendConfigurationPnDbContext> context)
    {
        try
        {
            return ComplianceModuleSwitch.IsEnabledAsync(context()).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            Console.WriteLine($"Reading the compliance module switch failed; it counts as off: {e.Message}");
            return false;
        }
    }

    /// <summary>The plugin's menu, with the compliance module's entry appended last when <paramref name="complianceModuleOn"/>.</summary>
    internal List<PluginMenuItemModel> BuildNavigationMenu(bool complianceModuleOn)
    {
        var pluginMenu = new List<PluginMenuItemModel>
        {
            new()
            {
                Name = "Properties",
                E2EId = "backend-configuration-pn-properties",
                Link = "/plugins/backend-configuration-pn/properties",
                Type = MenuItemTypeEnum.Link,
                Position = 9,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Properties",
                    E2EId = "backend-configuration-pn-properties",
                    DefaultLink = "/plugins/backend-configuration-pn/properties",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Properties",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Eigenschaften",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Ejendomme",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Властивості",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Properties",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Eigenschaften",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Ejendomme",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Властивості",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Workers",
                E2EId = "backend-configuration-pn-property-workers",
                Link = "/plugins/backend-configuration-pn/property-workers",
                Type = MenuItemTypeEnum.Link,
                Position = 8,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Workers",
                    E2EId = "backend-configuration-pn-property-workers",
                    DefaultLink = "/plugins/backend-configuration-pn/property-workers",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Workers",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Mitarbeiter",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Medarbejdere",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Працівники",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Workers",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Mitarbeiter",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Medarbejdere",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Працівники",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Task management",
                E2EId = "backend-configuration-pn-task-management",
                Link = "/plugins/backend-configuration-pn/task-management",
                Type = MenuItemTypeEnum.Link,
                Position = 5,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Task management",
                    E2EId = "backend-configuration-pn-task-management",
                    DefaultLink = "/plugins/backend-configuration-pn/task-management",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Ad-hoc-tasks",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Ad-hoc-Aufgaben",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Ad-hoc-opgaver",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Адміністративні завдання",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Ad-hoc-tasks",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Ad-hoc-Aufgaben",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Forefaldende opgaver",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Адміністративні завдання",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Reports",
                E2EId = "backend-configuration-pn-reportsv2",
                Link = "/plugins/backend-configuration-pn/reportsv2",
                Type = MenuItemTypeEnum.Link,
                Position = 1,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Reports",
                    E2EId = "backend-configuration-pn-reportsv2",
                    DefaultLink = "/plugins/backend-configuration-pn/reportsv2",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Reports",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Berichte",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Rapporter",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Звіти",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Reports",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Berichte",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Rapporter",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Звіти",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Documents",
                E2EId = "backend-configuration-pn-documents",
                Link = "/plugins/backend-configuration-pn/documents",
                Type = MenuItemTypeEnum.Link,
                Position = 7,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Documents",
                    E2EId = "backend-configuration-pn-documents",
                    DefaultLink = "/plugins/backend-configuration-pn/documents",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Word-documents",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Word-dokumente",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Word-dokumenter",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Word-документи",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Word-documents",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Word-dokumente",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Word-dokumenter",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Word-документи",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "PDF-archive",
                E2EId = "backend-configuration-pn-files",
                Link = "/plugins/backend-configuration-pn/files",
                Type = MenuItemTypeEnum.Link,
                Position = 6,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "PDF-archive",
                    E2EId = "backend-configuration-pn-files",
                    DefaultLink = "/plugins/backend-configuration-pn/files",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "PDF-archive",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "PDF-arkiv",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "PDF-arkiv",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "PDF-архів",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "PDF-archive",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "PDF-arkiv",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "PDF-arkiv",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "PDF-архів",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Active planned tasks",
                E2EId = "backend-configuration-pn-task-tracker",
                Link = "/plugins/backend-configuration-pn/task-tracker",
                Type = MenuItemTypeEnum.Link,
                Position = 4,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Active planned tasks",
                    E2EId = "backend-configuration-pn-task-tracker",
                    DefaultLink = "/plugins/backend-configuration-pn/task-tracker",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Active planned tasks",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Aktive geplante Aufgaben",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Aktive planlagte opgaver",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Активні заплановані завдання",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Task tracker",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Aufgabenverfolgung",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Aktive planlagte opgaver",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Відстежувач завдань",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "All planned tasks",
                E2EId = "backend-configuration-pn-task-wizard",
                Link = "/plugins/backend-configuration-pn/task-wizard",
                Type = MenuItemTypeEnum.Link,
                Position = 2,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "All planned tasks",
                    E2EId = "backend-configuration-pn-task-wizard",
                    DefaultLink = "/plugins/backend-configuration-pn/task-wizard",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "All planned tasks",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Alle geplanten Aufgaben",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Alle planlagte opgaver",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Всі заплановані завдання",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "All planned tasks",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Alle geplanten Aufgaben",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Alle planlagte opgaver",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Всі заплановані завдання",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Tasks and actions",
                E2EId = "backend-configuration-pn-calendar-task-list",
                Link = "/plugins/backend-configuration-pn/calendar-task-list",
                Type = MenuItemTypeEnum.Link,
                Position = 3,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Tasks and actions",
                    E2EId = "backend-configuration-pn-calendar-task-list",
                    DefaultLink = "/plugins/backend-configuration-pn/calendar-task-list",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Tasks and actions",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Aufgaben und Aktionen",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Opgaver og handlinger",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Завдання та дії",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Tasks and actions",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Aufgaben und Aktionen",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Opgaver og handlinger",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Завдання та дії",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Dashboard",
                E2EId = "backend-configuration-pn-statistics",
                Link = "/plugins/backend-configuration-pn/statistics",
                Type = MenuItemTypeEnum.Link,
                Position = 0,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Dashboard",
                    E2EId = "backend-configuration-pn-statistics",
                    DefaultLink = "/plugins/backend-configuration-pn/statistics",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Dashboard",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Ûberblick",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Overblik",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Дашборд",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Dashboard",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Ûberblick",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Overblik",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Дашборд",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                // PR-8: Settings UI for managing connected Google Drive
                // accounts. Sits as a peer to the other plugin pages (no
                // existing settings sub-tree to nest under) — restructuring
                // the menu just for this entry would be out of scope.
                Name = "Connected Google Drive accounts",
                E2EId = "backend-configuration-pn-google-drive-accounts",
                Link = "/plugins/backend-configuration-pn/google-drive-accounts",
                Type = MenuItemTypeEnum.Link,
                Position = 10,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Connected Google Drive accounts",
                    E2EId = "backend-configuration-pn-google-drive-accounts",
                    DefaultLink = "/plugins/backend-configuration-pn/google-drive-accounts",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Connected Google Drive accounts",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Verbundene Google Drive-Konten",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Tilsluttede Google Drive-konti",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Підключені облікові записи Google Drive",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Connected Google Drive accounts",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Verbundene Google Drive-Konten",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Tilsluttede Google Drive-konti",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Підключені облікові записи Google Drive",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Task list",
                E2EId = "backend-configuration-pn-task-list",
                Link = "/plugins/backend-configuration-pn/task-list",
                Type = MenuItemTypeEnum.Link,
                Position = 11,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Task list",
                    E2EId = "backend-configuration-pn-task-list",
                    DefaultLink = "/plugins/backend-configuration-pn/task-list",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Task list",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Aufgabenliste",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Opgaveliste",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Список завдань",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Task list",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Aufgabenliste",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Opgaveliste",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Список завдань",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                Name = "Reports v1",
                E2EId = "backend-configuration-pn-reports",
                Link = "/plugins/backend-configuration-pn/reports",
                Type = MenuItemTypeEnum.Link,
                Position = 9,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Reports v1",
                    E2EId = "backend-configuration-pn-reports",
                    DefaultLink = "/plugins/backend-configuration-pn/reports",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Reports v1",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Berichte v1",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Rapporter v1",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Звіти v1",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Reports v1",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Berichte v1",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Rapporter v1",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Звіти v1",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                // Distinct from "Task management" (Danish "Ad-hoc-opgaver"/
                // "Forefaldende opgaver" above) per the M5 plan's global
                // constraint #3 - this is the new dashboard, "Adhoc overblik".
                Name = "Adhoc overview",
                E2EId = "backend-configuration-pn-adhoc",
                Link = "/plugins/backend-configuration-pn/adhoc-tasks",
                Type = MenuItemTypeEnum.Link,
                Position = 12,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Adhoc overview",
                    E2EId = "backend-configuration-pn-adhoc",
                    DefaultLink = "/plugins/backend-configuration-pn/adhoc-tasks",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Adhoc overview",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Adhoc-Übersicht",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Adhoc overblik",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Огляд спеціальних завдань",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Adhoc overview",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Adhoc-Übersicht",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Adhoc overblik",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Огляд спеціальних завдань",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                // Standalone Compliance page (#1163), Angular route
                // /plugins/backend-configuration-pn/compliance-report.
                // Permissions stays empty on purpose: #1160 decision 6 makes the
                // page available to every authenticated plugin user, so there is
                // no claim gating here - the parent route's plugin-access check
                // is the whole boundary.
                //
                // KNOWN PLATFORM LIMITATION: the host inserts MenuItem rows on
                // FIRST install only, so this entry did not appear on databases
                // installed before it. The host did add its template at the next
                // boot, which is why PluginMenuSyncService (keyed on templates)
                // leaves it alone: add it from Advanced -> Navigation menu.
                // Do NOT disable and re-enable the plugin for it - disabling keeps
                // the MenuItem rows and enabling loads the whole menu again, so
                // every entry of this plugin would appear twice.
                Name = "Compliance",
                E2EId = "backend-configuration-pn-compliance-report",
                Link = "/plugins/backend-configuration-pn/compliance-report",
                Type = MenuItemTypeEnum.Link,
                Position = 13,
                MenuTemplate = new PluginMenuTemplateModel
                {
                    Name = "Compliance",
                    E2EId = "backend-configuration-pn-compliance-report",
                    DefaultLink = "/plugins/backend-configuration-pn/compliance-report",
                    Permissions = [],
                    Translations =
                    [
                        new()
                        {
                            LocaleName = LocaleNames.English,
                            Name = "Compliance",
                            Language = LanguageNames.English
                        },

                        new()
                        {
                            LocaleName = LocaleNames.German,
                            Name = "Überwachung",
                            Language = LanguageNames.German
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Danish,
                            Name = "Compliance",
                            Language = LanguageNames.Danish
                        },

                        new()
                        {
                            LocaleName = LocaleNames.Ukrainian,
                            Name = "Відповідність",
                            Language = LanguageNames.Ukrainian
                        }
                    ]
                },
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Compliance",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Überwachung",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Compliance",
                        Language = LanguageNames.Danish
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Ukrainian,
                        Name = "Відповідність",
                        Language = LanguageNames.Ukrainian
                    }
                ]
            },
            new()
            {
                // Tail biting (halebid) web admin, sub-project 3 of spec 2026-10-04-halebid-app-design: one group, one
                // child per page (roadmap N1, no in-page tabs). The group keeps the E2EId and position of the single
                // "Tail biting" link it replaces; PluginMenuSyncService turns an existing tenant's link row into it and
                // adds the children. Open to every plugin user; the tail-bite endpoints check worker/manager access per
                // property, and the web redirects a non-manager away from the manager-only pages.
                Name = "Dropdown",
                E2EId = TailBiteMenuE2EId,
                Link = "",
                Type = MenuItemTypeEnum.Dropdown,
                Position = 14,
                Translations = MenuTranslations("Tail biting", "Schwanzbeißen", "Halebid", "Кусання хвостів"),
                ChildItems =
                [
                    TailBiteMenuChild("overview", 0, MenuTranslations("Overview", "Überblick", "Overblik", "Огляд")),
                    TailBiteMenuChild("outbreaks", 1, MenuTranslations("Outbreaks", "Ausbrüche", "Udbrud", "Спалахи")),
                    TailBiteMenuChild("registrations", 2,
                        MenuTranslations("Registrations", "Registrierungen", "Registreringer", "Реєстрації")),
                    TailBiteMenuChild("locations", 3,
                        MenuTranslations("Locations and QR", "Standorte und QR", "Lokationer og QR", "Локації та QR")),
                    TailBiteMenuChild("rules", 4,
                        MenuTranslations("Outbreak rules", "Ausbruchsregeln", "Udbrudsregler", "Правила спалахів")),
                    TailBiteMenuChild("action-types", 5,
                        MenuTranslations("Action types", "Maßnahmenarten", "Handlingstyper", "Типи дій")),
                    TailBiteMenuChild("reports", 6, MenuTranslations("Reports", "Berichte", "Rapporter", "Звіти"))
                ]
            },
            new()
            {
                // flutter-chemistry web admin (spec §11, mockup web-admin.html): the Kemi group. Each screen adds
                // its child in the release that ships the screen, at its mockup position (Beholdning 0,
                // Lokationer 1, Rettigheder 2, Indstillinger 3, Historik 4), so no release shows a dead link.
                // The children carry no permissions: every plugin user sees them, and ChemicalsController's
                // policy and first-user gate are the boundary. Existing tenants get the group, and every child
                // added later, from PluginMenuSyncService at startup (SeedDatabase).
                Name = "Dropdown",
                E2EId = ChemicalsMenuE2EId,
                Link = "",
                Type = MenuItemTypeEnum.Dropdown,
                Position = 15,
                Translations = MenuTranslations("Chemicals", "Chemikalien", "Kemi", "Хімікати"),
                ChildItems =
                [
                    // W1 has its own path: the host marks a menu link active on every URL it prefixes, so a
                    // link to the bare Kemi root would light up on every Kemi screen. Angular redirects the
                    // root (the Plan D digest link) to it.
                    ChemicalsMenuChild("inventory", 0,
                        MenuTranslations("Inventory", "Bestand", "Beholdning", "Запаси")),
                    ChemicalsMenuChild("locations", 1,
                        MenuTranslations("Locations", "Standorte", "Lokationer", "Локації")),
                    ChemicalsMenuChild("permissions", 2,
                        MenuTranslations("Permissions", "Berechtigungen", "Rettigheder", "Дозволи")),
                    ChemicalsMenuChild("settings", 3,
                        MenuTranslations("Settings", "Einstellungen", "Indstillinger", "Налаштування")),
                    ChemicalsMenuChild("history", 4,
                        MenuTranslations("History", "Verlauf", "Historik", "Історія"))
                ]
            },
            // Notification dashboard, phase 1 (task reminders). Admin only: NotificationLogController is admin-only
            // and the Angular route has IsAdminGuard; PluginMenuSyncService.ApplyAdminOnlyOnce hides the entry from
            // non-admins by giving it the "eForm admins" security group, once. Existing tenants get it from the sync.
            MenuLink(NotificationsMenuE2EId, NotificationsLink, 16,
                MenuTranslations("Notifications", "Benachrichtigungen", "Notifikationer", "Сповіщення"))
        };

        if (complianceModuleOn)
        {
            pluginMenu.AddRange(ComplianceModuleMenuEntries());
        }

        return pluginMenu;
    }

    /// <summary>
    /// E2EId of the single "Compliance (ny)" link the module had before its own menu (M1). It is no longer listed:
    /// a tenant that still has it (switched on before M1) loses it at the next startup or switch-on, when it gets
    /// <see cref="ComplianceModuleMenuEntries"/> instead.
    /// </summary>
    internal const string LegacyComplianceModuleMenuE2EId = "backend-configuration-pn-compliance-module";

    /// <summary>E2EId of "Egenkontrol" (link to Program; the page keeps the tabs Program to Rapporter).</summary>
    internal const string ComplianceEgenkontrolMenuE2EId = "backend-configuration-pn-compliance-egenkontrol";

    /// <summary>E2EId of "Tjeklister" (link to the templates page).</summary>
    internal const string ComplianceTjeklisterMenuE2EId = "backend-configuration-pn-compliance-tjeklister";

    /// <summary>E2EId of the "Ejendomme" group; each page's child adds <c>-{name}</c>.</summary>
    internal const string ComplianceEjendommeMenuE2EId = "backend-configuration-pn-compliance-ejendomme";

    /// <summary>E2EId of the "Medarbejdere" group; each page's child adds <c>-{name}</c>.</summary>
    internal const string ComplianceMedarbejdereMenuE2EId = "backend-configuration-pn-compliance-medarbejdere";

    private const string ComplianceModuleLink = "/plugins/backend-configuration-pn/compliance-module";

    /// <summary>
    /// The compliance module's menu (M1), last in the root menu in this order: Egenkontrol, Tjeklister, Ejendomme ▸
    /// (Oversigt, Opsætning, Områder), Medarbejdere ▸ (Oversigt, Opsætning). Listed only while the module is on, and
    /// admin only: the switch-on request creates every row with the "eForm admins" security group
    /// (PluginMenuSyncService.EnsureAdminOnlyEntries), the controllers are admin only and the Angular routes have
    /// IsAdminGuard. The host marks a menu link active on every URL it prefixes, so no link here prefixes another:
    /// the two overviews have their own leaf path (properties/overview, workers/overview), and Angular redirects the
    /// old properties and workers paths to them. The existing "Compliance" entry (compliance-report) is another one.
    /// </summary>
    internal static List<PluginMenuItemModel> ComplianceModuleMenuEntries() =>
    [
        MenuLink(ComplianceEgenkontrolMenuE2EId, $"{ComplianceModuleLink}/program", 17,
            MenuTranslations("Egenkontrol", "Egenkontrol", "Egenkontrol", "Egenkontrol")),
        MenuLink(ComplianceTjeklisterMenuE2EId, $"{ComplianceModuleLink}/templates", 18,
            MenuTranslations("Checklists", "Checklisten", "Tjeklister", "Чек-листи")),
        ComplianceMenuGroup(ComplianceEjendommeMenuE2EId, 19,
            MenuTranslations("Properties", "Liegenschaften", "Ejendomme", "Обʼєкти"),
            ComplianceMenuChild(ComplianceEjendommeMenuE2EId, "oversigt", "properties/overview", 0, Overview()),
            ComplianceMenuChild(ComplianceEjendommeMenuE2EId, "opsaetning", "properties/setup", 1, Setup()),
            ComplianceMenuChild(ComplianceEjendommeMenuE2EId, "omraader", "areas", 2,
                MenuTranslations("Areas", "Bereiche", "Områder", "Зони"))),
        ComplianceMenuGroup(ComplianceMedarbejdereMenuE2EId, 20,
            MenuTranslations("Workers", "Mitarbeiter", "Medarbejdere", "Працівники"),
            ComplianceMenuChild(ComplianceMedarbejdereMenuE2EId, "oversigt", "workers/overview", 0, Overview()),
            ComplianceMenuChild(ComplianceMedarbejdereMenuE2EId, "opsaetning", "workers/setup", 1, Setup()))
    ];

    /// <summary>
    /// M2: while the module is on, the old entries it covers keep their place, pages and security groups, and their
    /// names get " (gammel)" (en " (old)", de " (alt)", uk " (старе)"): Medarbejdere (property-workers), Ejendomme
    /// (properties) and Compliance (compliance-report, which Egenkontrol › Status replaces). Switching off takes the
    /// suffix off again (PluginMenuSyncService.MenuNameSuffix). Each is also found by its exact link: an entry an
    /// admin moved into a group can carry the group's E2EId and no template.
    /// </summary>
    internal static readonly MenuNameSuffix LegacyMenuSuffix = new(
        ["backend-configuration-pn-property-workers", "backend-configuration-pn-properties",
            "backend-configuration-pn-compliance-report"],
        ["/plugins/backend-configuration-pn/property-workers", "/plugins/backend-configuration-pn/properties",
            "/plugins/backend-configuration-pn/compliance-report"],
        new Dictionary<string, string>
        {
            [LocaleNames.Danish] = " (gammel)",
            [LocaleNames.English] = " (old)",
            [LocaleNames.German] = " (alt)",
            [LocaleNames.Ukrainian] = " (старе)"
        });

    /// <summary>Every E2EId of <see cref="ComplianceModuleMenuEntries"/>: the four entries and every child.</summary>
    internal static List<string> ComplianceModuleMenuE2EIds() =>
        ComplianceModuleMenuEntries().SelectMany(x => x.ChildItems.Select(c => c.E2EId).Prepend(x.E2EId)).ToList();

    private static List<PluginMenuTranslationModel> Overview() =>
        MenuTranslations("Overview", "Übersicht", "Oversigt", "Огляд");

    private static List<PluginMenuTranslationModel> Setup() =>
        MenuTranslations("Setup", "Einrichtung", "Opsætning", "Налаштування");

    private static PluginMenuItemModel ComplianceMenuGroup(string e2eId, int position,
        List<PluginMenuTranslationModel> translations, params PluginMenuItemModel[] children) =>
        new()
        {
            Name = "Dropdown",
            E2EId = e2eId,
            Link = "",
            Type = MenuItemTypeEnum.Dropdown,
            Position = position,
            Translations = translations,
            ChildItems = [.. children]
        };

    /// <summary>One page under a compliance group: E2EId <c>{groupE2EId}-{name}</c>, link under the module's root.</summary>
    private static PluginMenuItemModel ComplianceMenuChild(string groupE2EId, string name, string path, int position,
        List<PluginMenuTranslationModel> translations) =>
        MenuLink($"{groupE2EId}-{name}", $"{ComplianceModuleLink}/{path}", position, translations);

    /// <summary>E2EId of the notification dashboard's menu link (admin only).</summary>
    internal const string NotificationsMenuE2EId = "backend-configuration-pn-notifications";

    private const string NotificationsLink = "/plugins/backend-configuration-pn/notifications";

    /// <summary>
    /// Menu entries only admins should see. The host shows a menu row without security groups to every user, so
    /// PluginMenuSyncService.ApplyAdminOnlyOnce gives each of these the admin security group, once per tenant.
    /// </summary>
    internal static readonly IReadOnlyList<string> AdminOnlyMenuE2EIds = [NotificationsMenuE2EId];

    /// <summary>Marks that <see cref="AdminOnlyMenuE2EIds"/> were made admin only; after that no menu row is touched.</summary>
    internal const string NotificationsMenuAdminOnlyMarkerName =
        "BackendConfigurationSettings:NotificationsMenuAdminOnlyApplied";

    /// <summary>A menu link (top-level, or a page under a group) with no permissions.</summary>
    private static PluginMenuItemModel MenuLink(string e2eId, string link, int position,
        List<PluginMenuTranslationModel> translations)
    {
        var englishName = translations.Single(t => t.LocaleName == LocaleNames.English).Name;
        return new PluginMenuItemModel
        {
            Name = englishName,
            E2EId = e2eId,
            Link = link,
            Type = MenuItemTypeEnum.Link,
            Position = position,
            MenuTemplate = new PluginMenuTemplateModel
            {
                Name = englishName,
                E2EId = e2eId,
                DefaultLink = link,
                Permissions = [],
                Translations = [.. translations]
            },
            Translations = [.. translations]
        };
    }

    /// <summary>E2EId of the Kemi menu group; each screen's child adds <c>-{path}</c>.</summary>
    private const string ChemicalsMenuE2EId = "backend-configuration-pn-chemicals";

    /// <summary>E2EId of the Halebid (tail biting) menu group; each page's child adds <c>-{path}</c>.</summary>
    private const string TailBiteMenuE2EId = "backend-configuration-pn-tail-bite";

    /// <summary>
    /// Material Symbols glyph of a menu entry, by E2EId: a group, or a page under one. PluginMenuItemModel has no icon,
    /// so PluginMenuSyncService.ApplyDefaultIcons writes these onto the menu rows at startup.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> DefaultMenuIcons = new Dictionary<string, string>
    {
        // Both were seeded without a glyph, unlike their siblings: a flask for Kemi, a paw for tail biting.
        [ChemicalsMenuE2EId] = "science",
        [TailBiteMenuE2EId] = "pets",
        [$"{TailBiteMenuE2EId}-overview"] = "dashboard",
        [$"{TailBiteMenuE2EId}-outbreaks"] = "warning",
        [$"{TailBiteMenuE2EId}-registrations"] = "list_alt",
        [$"{TailBiteMenuE2EId}-locations"] = "qr_code_2",
        [$"{TailBiteMenuE2EId}-rules"] = "rule",
        [$"{TailBiteMenuE2EId}-action-types"] = "checklist_rtl",
        [$"{TailBiteMenuE2EId}-reports"] = "bar_chart",
        [NotificationsMenuE2EId] = "notifications"
    };

    /// <summary>
    /// Material Symbols glyph of the compliance module's root entries (M1), Skallen's page icons. Kept apart from
    /// <see cref="DefaultMenuIcons"/>, whose entries are always listed: these are written with the rows, by the
    /// switch-on and the startup sync.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> ComplianceModuleMenuIcons = new Dictionary<string, string>
    {
        [ComplianceEgenkontrolMenuE2EId] = "verified",
        [ComplianceTjeklisterMenuE2EId] = "library_books",
        [ComplianceEjendommeMenuE2EId] = "home_work",
        [ComplianceMedarbejdereMenuE2EId] = "group"
    };

    /// <summary>The Kemi module root; each screen's link adds <c>/{path}</c>.</summary>
    private const string ChemicalsLink = "/plugins/backend-configuration-pn/chemicals";

    /// <summary>The Halebid module root; each page's link adds <c>/{path}</c>.</summary>
    private const string TailBiteLink = "/plugins/backend-configuration-pn/tail-bite";

    /// <summary>One Kemi screen: <c>/plugins/backend-configuration-pn/chemicals/{path}</c>.</summary>
    private static PluginMenuItemModel ChemicalsMenuChild(string path, int position,
        List<PluginMenuTranslationModel> translations) =>
        GroupMenuChild(ChemicalsMenuE2EId, ChemicalsLink, path, position, translations);

    /// <summary>One Halebid page: <c>/plugins/backend-configuration-pn/tail-bite/{path}</c>.</summary>
    private static PluginMenuItemModel TailBiteMenuChild(string path, int position,
        List<PluginMenuTranslationModel> translations) =>
        GroupMenuChild(TailBiteMenuE2EId, TailBiteLink, path, position, translations);

    /// <summary>One page under a group: E2EId <c>{groupE2EId}-{path}</c>, link <c>{groupLink}/{path}</c>, no permissions.</summary>
    private static PluginMenuItemModel GroupMenuChild(string groupE2EId, string groupLink, string path, int position,
        List<PluginMenuTranslationModel> translations) =>
        MenuLink($"{groupE2EId}-{path}", $"{groupLink}/{path}", position, translations);

    private static List<PluginMenuTranslationModel> MenuTranslations(string english, string german, string danish,
        string ukrainian) =>
    [
        new() { LocaleName = LocaleNames.English, Name = english, Language = LanguageNames.English },
        new() { LocaleName = LocaleNames.German, Name = german, Language = LanguageNames.German },
        new() { LocaleName = LocaleNames.Danish, Name = danish, Language = LanguageNames.Danish },
        new() { LocaleName = LocaleNames.Ukrainian, Name = ukrainian, Language = LanguageNames.Ukrainian }
    ];

    public MenuModel HeaderMenu(IServiceProvider serviceProvider)
    {
        var localizationService = serviceProvider
            .GetService<IBackendConfigurationLocalizationService>();

        var result = new MenuModel();
        result.LeftMenu.Add(new MenuItemModel
        {
            Name = localizationService?.GetString("BackendConfiguration"),
            E2EId = "backend-configuration-pn",
            Link = "",
            Guards = [BackendConfigurationClaims.AccessBackendConfigurationPlugin],
            MenuItems =
            [
                new()
                {
                    Name = localizationService?.GetString("Properties"),
                    E2EId = "backend-configuration-properties",
                    Link = "/plugins/backend-configuration/properties",
                    Guards = [],
                    Position = 0
                },

                new()
                {
                    Name = localizationService?.GetString("Property workers"),
                    E2EId = "backend-configuration-workers",
                    Link = "/plugins/backend-configuration/workers",
                    Guards = [],
                    Position = 1
                },

                new()
                {
                    Name = localizationService?.GetString("Task management"),
                    E2EId = "backend-configuration-task-management",
                    Link = "/plugins/backend-configuration/task-management",
                    Guards = [],
                    Position = 2
                },

                new()
                {
                    Name = localizationService?.GetString("Documents"),
                    E2EId = "backend-configuration-documents",
                    Link = "/plugins/backend-configuration/documents",
                    Guards = [],
                    Position = 3
                },

                new()
                {
                    Name = localizationService?.GetString("Files"),
                    E2EId = "backend-configuration-files",
                    Link = "/plugins/backend-configuration/files",
                    Guards = [],
                    Position = 4
                },

                new()
                {
                    Name = localizationService?.GetString("Task tracker"),
                    E2EId = "backend-configuration-task-tracker",
                    Link = "/plugins/backend-configuration/task-tracker",
                    Guards = [],
                    Position = 5
                },

                new()
                {
                    Name = localizationService?.GetString("Task wizard"),
                    E2EId = "backend-configuration-task-wizard",
                    Link = "/plugins/backend-configuration/task-wizard",
                    Guards = [],
                    Position = 6
                },

                new()
                {
                    Name = localizationService?.GetString("Statistics"),
                    E2EId = "backend-configuration-statistics",
                    Link = "/plugins/backend-configuration/statistics",
                    Guards = [],
                    Position = 7
                }
            ]
        });
        return result;
    }

    public void SeedDatabase(string connectionString)
    {
        // Get DbContext
        var contextFactory = new BackendConfigurationPnContextFactory();
        using var context = contextFactory.CreateDbContext([connectionString]);
        // Seed configuration
        BackendConfigurationPluginSeed.SeedData(context);

        var angularDbConnectionString = connectionString.Replace(
            "eform-backend-configuration-plugin",
            "Angular");
        var baseDbContext = new BaseDbContextFactory();
        using var baseDb = baseDbContext.CreateDbContext([angularDbConnectionString]);

        // lookup the user role
        var userRole = baseDb.Roles.Single(x => x.Name == "user");
        // lookup "Access BackendConfiguration Plugin" permission for the plugin and give the user role access
        var permissionsToEnable = new List<string>
        {
            "Access BackendConfiguration Plugin",
            "Get properties",
            "Enable document management",
            "Enable task management",
            "Enable time registration"
        };
        foreach (var permissionToEnable in permissionsToEnable)
        {
            var backendConfigurationPluginPermission =
                context.PluginPermissions.SingleOrDefault(x =>
                    x.PermissionName == permissionToEnable);
            if (backendConfigurationPluginPermission != null)
            {
                // set PluginGroupPermissions to enabled for the user role
                var userRolePluginPermissions = context.PluginGroupPermissions.FirstOrDefault(x =>
                    x.PermissionId == backendConfigurationPluginPermission.Id &&
                    x.GroupId == userRole.Id);
                if (userRolePluginPermissions != null)
                {
                    userRolePluginPermissions.IsEnabled = true;
                    context.SaveChanges();
                }
            }
        }

        // The compliance module's entries never go through Run below, which writes a row without a security group:
        // while the module is on they are added here, with the admin group, when their templates are missing (a
        // switch-off that removed them but failed to write the flag), and the old single link is replaced. Its own try, before Run, so a failure here neither
        // stops the plugin nor the sync of the other entries. A failed flag read counts as off.
        if (IsComplianceModuleOn(() => context))
        {
            try
            {
                EnsureComplianceModuleEntry(baseDb);
            }
            catch (Exception e)
            {
                const string consequence = "The compliance module is on, but adding its admin-only menu entry at "
                    + "startup failed; it is retried at the next startup (turning the module on again also adds it).";
                Console.WriteLine($"{consequence} {e}");
                SentrySdk.CaptureException(new InvalidOperationException(consequence, e));
            }
        }

        // Menu entries added after a tenant installed the plugin (the Kemi group and its
        // children, the Halebid group that replaces the old "Tail biting" link) reach that
        // tenant's menu here; the host seeds MenuItems on install only.
        // Runs before the host's startup menu pass. Wrapped: a menu sync failure must not
        // stop the plugin from loading.
        try
        {
            var menuSync = new PluginMenuSyncService(baseDb);
            menuSync.Run(PluginId, BuildNavigationMenu(false));
            menuSync.ApplyDefaultIcons(PluginId, DefaultMenuIcons);
        }
        catch (Exception e)
        {
            // Not retried: later in this boot the host adds the missing templates without
            // their menu items, and the next sync reads a template as "offered" and leaves it.
            const string consequence = "PluginMenuSync failed at startup: menu entries it would have added "
                + "(the Kemi group, the Halebid pages) may stay hidden on this tenant and will not be retried. "
                + "An admin can add them from Advanced -> Navigation menu.";
            Console.WriteLine($"{consequence} {e}");
            SentrySdk.CaptureException(new InvalidOperationException(consequence, e));
        }

        // M2: while the compliance module is on, the old entries it covers are named " (gammel)". After Run, so an old
        // entry Run just added is marked too; idempotent, so it neither doubles the suffix nor undoes a rename, and it
        // also marks an old entry an admin recreated or a host "reset menu" brought back. Its own try, as above.
        if (IsComplianceModuleOn(() => context))
        {
            try
            {
                new PluginMenuSyncService(baseDb).ApplySuffix(LegacyMenuSuffix);
            }
            catch (Exception e)
            {
                const string consequence = "The compliance module is on, but marking its old menu entries \" (gammel)\" "
                    + "at startup failed; it is retried at the next startup.";
                Console.WriteLine($"{consequence} {e}");
                SentrySdk.CaptureException(new InvalidOperationException(consequence, e));
            }
        }

        // Its own try: hiding the notification dashboard's menu entry from non-admins must neither stop the plugin
        // from loading nor be skipped because the Kemi/Halebid sync above failed. Runs once per tenant (marker).
        try
        {
            new PluginMenuSyncService(baseDb).ApplyAdminOnlyOnce(PluginId, AdminOnlyMenuE2EIds, context,
                NotificationsMenuAdminOnlyMarkerName);
        }
        catch (Exception e)
        {
            const string consequence = "PluginMenuSync failed to make the Notifications menu entry admin only: "
                + "it may be visible to non-admins (the page and its API stay admin only). It is retried at the next "
                + "startup; an admin can also set its security group in Advanced -> Navigation menu.";
            Console.WriteLine($"{consequence} {e}");
            SentrySdk.CaptureException(new InvalidOperationException(consequence, e));
        }
    }

    /// <summary>
    /// The compliance module's menu at startup, while the module is on. Every row of it stays on the "eForm admins"
    /// group alone (R17-menu A: a hand-added group is removed). When the plugin is installed and enabled and has its
    /// menu (not a fresh install, which the host's loader owns):
    /// <list type="bullet">
    /// <item>a tenant that still has the old single "Compliance (ny)" link (switched on before M1) loses it and gets
    /// every entry of the module's menu, in one transaction;</item>
    /// <item>otherwise an entry is added only when the tenant has no template for it (for a group: for none of its
    /// pages). An existing template means the entry was offered: an admin who deleted the item in the menu editor
    /// keeps it deleted, as PluginMenuSyncService.Run.</item>
    /// </list>
    /// </summary>
    private static void EnsureComplianceModuleEntry(BaseDbContext baseDb)
    {
        var sync = new PluginMenuSyncService(baseDb);
        sync.KeepOnlyAdminGroup(ComplianceModuleMenuE2EIds());
        const int enabledStatus = 2; // eFormAPI.Web.Hosting.Enums.PluginStatus.Enabled (host enum)
        var pluginRowId = baseDb.EformPlugins.AsNoTracking()
            .Where(x => x.PluginId == Id && x.Status == enabledStatus)
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
        if (pluginRowId == null)
        {
            return;
        }

        var offered = baseDb.MenuTemplates.AsNoTracking()
            .Where(x => x.EformPluginId == pluginRowId)
            .Select(x => x.E2EId)
            .ToHashSet();
        if (offered.Count == 0)
        {
            return;
        }

        var hasLegacyLink = offered.Contains(LegacyComplianceModuleMenuE2EId)
                            || baseDb.MenuItems.Any(x => x.E2EId == LegacyComplianceModuleMenuE2EId);
        bool WasOffered(PluginMenuItemModel entry) => entry.Type == MenuItemTypeEnum.Link
            ? offered.Contains(entry.MenuTemplate.E2EId)
            : entry.ChildItems.Any(c => offered.Contains(c.MenuTemplate.E2EId));

        var missing = ComplianceModuleMenuEntries().Where(entry => hasLegacyLink || !WasOffered(entry)).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        sync.EnsureAdminOnlyEntries(pluginRowId.Value, missing, ComplianceModuleMenuIcons,
            hasLegacyLink ? [LegacyComplianceModuleMenuE2EId] : []);
    }

    public PluginPermissionsManager GetPermissionsManager(string connectionString)
    {
        var contextFactory = new BackendConfigurationPnContextFactory();
        var context = contextFactory.CreateDbContext([connectionString]);
        return new PluginPermissionsManager(context);
    }
}