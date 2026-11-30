/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
*/

namespace BackendConfiguration.Pn.Integration.Test;

using System.Globalization;
using System.Threading;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.CalendarAssignmentReconciliation;
using BackendConfiguration.Pn.Services.CalendarChangeNotification;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using eFormCore;
using GrpcCore = global::Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NSubstitute;
using SdkCase = Microting.eForm.Infrastructure.Data.Entities.Case;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using BcPlanningSite = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PlanningSite;

/// <summary>
/// End to end: a task completed from the mobile app (<see cref="EventsGrpcService.CompleteEvent"/>)
/// must show up as completed in the compliance report
/// (<see cref="BackendConfigurationComplianceReportService"/>), exactly like a task completed
/// on the web or in the legacy app.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceReportAppCompletionTests : TestBaseSetup
{
    private sealed class TestServerCallContext : GrpcCore.ServerCallContext
    {
        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test-peer";
        protected override DateTime DeadlineCore => DateTime.MaxValue;
        protected override GrpcCore.Metadata RequestHeadersCore { get; } = new();
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override GrpcCore.Metadata ResponseTrailersCore { get; } = new();
        protected override GrpcCore.Status StatusCore { get; set; }
        protected override GrpcCore.WriteOptions? WriteOptionsCore { get; set; }

        protected override GrpcCore.AuthContext AuthContextCore { get; } =
            new(string.Empty, new Dictionary<string, List<GrpcCore.AuthProperty>>());

        protected override GrpcCore.ContextPropagationToken CreatePropagationTokenCore(
            GrpcCore.ContextPropagationOptions? options) => throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(GrpcCore.Metadata responseHeaders)
            => Task.CompletedTask;
    }

    private sealed record Scenario(
        EventsGrpcService Service, int PropertyId, int ArpId, int ComplianceId, int SdkCaseId,
        int SiteId, DateTime Deadline);

    private async Task<Scenario> SeedOpenOccurrenceAsync(string label, DateTime deadline, bool realCalendar = false)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var core = await GetCore();
        var language = await MicrotingDbContext!.Languages.FirstAsync();

        var checkList = new CheckList
        {
            Label = $"{label}-{suffix}", ParentId = null, WorkflowState = Constants.WorkflowStates.Created
        };
        await MicrotingDbContext.CheckLists.AddAsync(checkList);
        await MicrotingDbContext.SaveChangesAsync();

        var site = new Site
        {
            Name = $"{label}-worker-{suffix}",
            MicrotingUid = Random.Shared.Next(500000, 999999),
            LanguageId = language.Id,
            WorkflowState = Constants.WorkflowStates.Created
        };
        await MicrotingDbContext.Sites.AddAsync(site);
        await MicrotingDbContext.SaveChangesAsync();

        var sdkCase = new SdkCase
        {
            SiteId = site.Id, CheckListId = checkList.Id, Status = 66, MicrotingUid = null,
            WorkflowState = Constants.WorkflowStates.Created
        };
        await MicrotingDbContext.Cases.AddAsync(sdkCase);
        await MicrotingDbContext.SaveChangesAsync();

        var area = new Area
        {
            Type = AreaTypesEnum.Type1, ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.Areas.AddAsync(area);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var property = new BcProperty
        {
            Name = $"{label}-{suffix}", ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var areaRule = new AreaRule
        {
            AreaId = area.Id, PropertyId = property.Id, EformId = checkList.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRules.AddAsync(areaRule);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var planning = new Planning
        {
            Enabled = true, RepeatEvery = 1, RepeatType = RepeatType.Week,
            StartDate = deadline.AddDays(-28), DayOfWeek = deadline.DayOfWeek,
            RelatedEFormId = checkList.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.Plannings.AddAsync(planning);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var arp = new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id, PropertyId = property.Id, AreaId = area.Id,
            ItemPlanningId = planning.Id, StartDate = deadline.AddDays(-28), Status = true,
            RepeatType = 2, RepeatEvery = 1, DayOfWeek = (int)deadline.DayOfWeek,
            ComplianceEnabled = true,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRulePlannings.AddAsync(arp);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        await BackendConfigurationPnDbContext.PlanningSites.AddAsync(new BcPlanningSite
        {
            AreaRulePlanningsId = arp.Id, SiteId = site.Id, AreaId = area.Id, AreaRuleId = areaRule.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var compliance = new Compliance
        {
            ItemName = $"{label}-item", PlanningId = planning.Id, PropertyId = property.Id, AreaId = area.Id,
            Deadline = deadline, StartDate = deadline.AddDays(-7),
            MicrotingSdkCaseId = sdkCase.Id, MicrotingSdkeFormId = checkList.Id, Version = 1,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.Compliances.AddAsync(compliance);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var planningCase = new PlanningCase
        {
            PlanningId = planning.Id, Status = 66, MicrotingSdkCaseId = sdkCase.Id,
            MicrotingSdkeFormId = checkList.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext.PlanningCases.AddAsync(planningCase);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        await ItemsPlanningPnDbContext.PlanningCaseSites.AddAsync(new PlanningCaseSite
        {
            PlanningCaseId = planningCase.Id, PlanningId = planning.Id, Status = 66,
            MicrotingSdkCaseId = sdkCase.Id, MicrotingSdkSiteId = (int)site.MicrotingUid!,
            MicrotingCheckListSitId = checkList.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var siteResolver = Substitute.For<IGrpcSiteResolver>();
        siteResolver.GetSdkSiteIdAsync().Returns(Task.FromResult(site.Id));
        siteResolver.GetSiteLanguageIdAsync(Arg.Any<int?>()).Returns(Task.FromResult<int?>(language.Id));

        var access = Substitute.For<IBackendConfigurationUserPropertyAccess>();
        access.HasAccessAsync(site.Id, property.Id).Returns(Task.FromResult(true));

        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(core);

        var calendar = BuildCalendar(realCalendar, language, coreHelper);

        var service = new EventsGrpcService(
            calendar,
            Substitute.For<IBackendConfigurationPropertiesService>(),
            access,
            siteResolver,
            coreHelper,
            BackendConfigurationPnDbContext,
            ItemsPlanningPnDbContext,
            Substitute.For<IEventDeployService>(),
            TestContextLogger<EventsGrpcService>.Instance);

        return new Scenario(service, property.Id, arp.Id, compliance.Id, sdkCase.Id, site.Id, deadline);
    }

    private static IUserService StubUser(Language language)
    {
        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(1);
        userService.GetCurrentUserLanguage().Returns(Task.FromResult(language));
        return userService;
    }

    /// <summary>
    /// The real calendar (so the completion echo reads the week as production does), or a
    /// stub returning an empty week.
    /// </summary>
    private IBackendConfigurationCalendarService BuildCalendar(
        bool real, Language language, IEFormCoreService coreHelper)
    {
        if (!real)
        {
            var stub = Substitute.For<IBackendConfigurationCalendarService>();
            stub.GetTasksForWeek(Arg.Any<CalendarTaskRequestModel>())
                .Returns(new OperationDataResult<List<CalendarTaskResponseModel>>(
                    true, new List<CalendarTaskResponseModel>()));
            return stub;
        }

        return new BackendConfigurationCalendarService(
            new BackendConfigurationLocalizationService(), StubUser(language),
            BackendConfigurationPnDbContext!, coreHelper, Substitute.For<IEventDeployService>(),
            ItemsPlanningPnDbContext!, Substitute.For<IBackendConfigurationTaskWizardService>(),
            Substitute.For<ICalendarAssignmentReconciliationService>(),
            Substitute.For<ICalendarChangeNotifier>(),
            TestContextLogger<BackendConfigurationCalendarService>.Instance,
            Substitute.For<ICalendarOccurrenceRetractionService>(),
            Substitute.For<ICalendarPastSeriesBackfillService>(),
            new WorkerTagMembershipService(coreHelper, BackendConfigurationPnDbContext!));
    }

    private BackendConfigurationComplianceReportService BuildReportService(Core core)
    {
        var userService = StubUser(new Language { Id = 1, Name = "English", LanguageCode = "en-US" });
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));
        return new BackendConfigurationComplianceReportService(
            new BackendConfigurationLocalizationService(), userService,
            BackendConfigurationPnDbContext!, coreHelper, ItemsPlanningPnDbContext!,
            TestContextLogger<BackendConfigurationComplianceReportService>.Instance,
            new WorkerTagMembershipService(coreHelper, BackendConfigurationPnDbContext!));
    }

    private static CompleteEventRequest AppRequest(Scenario s, DateTimeOffset tap) => new()
    {
        EventId = s.ArpId.ToString(CultureInfo.InvariantCulture),
        Completed = true,
        CompletedBy = "app-worker",
        ClientTsUnix = tap.ToUnixTimeSeconds(),
        ComplianceId = s.ComplianceId,
        MicrotingSdkCaseId = s.SdkCaseId,
        Comment = string.Empty,
        // The app always sends the event's plan day when the worker did not pick another date.
        DoneAtUserModifiable = s.Deadline.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
    };

    /// <summary>
    /// The report's period presets all end TODAY (compliance-report-state.service.ts,
    /// periodBounds), so the request window here is [today - 30, today].
    /// </summary>
    private static ComplianceReportRequestModel UpToToday(DateTime todayDk, int propertyId) => new()
    {
        DateFrom = todayDk.AddDays(-30), DateTo = todayDk, Status = "all",
        PropertyId = propertyId, PageIndex = 0, PageSize = 0,
        BoardIds = [], TagIds = [], SiteIds = []
    };

    /// <summary>
    /// Guard: an occurrence dated today, completed today from the app, is listed as completed.
    /// </summary>
    [Test]
    public async Task AppCompletion_OfTodaysOccurrence_IsCompletedInComplianceReport()
    {
        var core = await GetCore();
        var tap = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var todayDk = ComplianceFutureTaskGuard.TodayInCopenhagen(tap.UtcDateTime);
        var s = await SeedOpenOccurrenceAsync("app-today", todayDk);

        await s.Service.CompleteEvent(AppRequest(s, tap), new TestServerCallContext());

        var index = await BuildReportService(core).Index(UpToToday(todayDk, s.PropertyId));
        Assert.That(index.Success, Is.True, index.Message);
        var row = index.Model!.Entities.SingleOrDefault(r => r.ComplianceId == s.ComplianceId);
        Assert.That(row, Is.Not.Null, "the app-completed occurrence must be listed");
        Assert.That(row!.Completed, Is.True);
    }

    /// <summary>
    /// Customer 855: a legacy task's deadline is the end of its period, so the app's default
    /// done date was in the future and the report (which ends today) could not list it.
    /// </summary>
    [Test]
    public async Task AppCompletion_BeforeAFutureDeadline_IsCompletedTodayInComplianceReport()
    {
        var core = await GetCore();
        var tap = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var todayDk = ComplianceFutureTaskGuard.TodayInCopenhagen(tap.UtcDateTime);
        var s = await SeedOpenOccurrenceAsync("app-future-deadline", todayDk.AddDays(7));

        await s.Service.CompleteEvent(AppRequest(s, tap), new TestServerCallContext());

        var index = await BuildReportService(core).Index(UpToToday(todayDk, s.PropertyId));
        Assert.That(index.Success, Is.True, index.Message);
        var row = index.Model!.Entities.SingleOrDefault(r => r.ComplianceId == s.ComplianceId);
        Assert.That(row, Is.Not.Null, "the app-completed occurrence must be listed in a period ending today");
        Assert.Multiple(() =>
        {
            Assert.That(row!.Completed, Is.True);
            Assert.That(row.TaskDate, Is.EqualTo(todayDk.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        });

        var sdkCase = await MicrotingDbContext!.Cases.AsNoTracking().FirstAsync(x => x.Id == s.SdkCaseId);
        Assert.Multiple(() =>
        {
            Assert.That(sdkCase.Status, Is.EqualTo(100));
            Assert.That(sdkCase.DoneAt, Is.EqualTo(tap.UtcDateTime),
                "DoneAt must not lie after the completion instant");
            Assert.That(sdkCase.DoneAtUserModifiable, Is.EqualTo(tap.UtcDateTime));
        });
    }

    /// <summary>
    /// Guard for the completion echo, read through the REAL calendar: it stays keyed on the
    /// event's plan day (the app's local key), whether or not the done date was clamped.
    /// </summary>
    [TestCase(0)]
    [TestCase(7)]
    [TestCase(-3)]
    public async Task AppCompletion_Echo_StaysOnThePlanDay(int deadlineOffsetDays)
    {
        var tap = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var todayDk = ComplianceFutureTaskGuard.TodayInCopenhagen(tap.UtcDateTime);
        var s = await SeedOpenOccurrenceAsync(
            $"app-echo{deadlineOffsetDays}", todayDk.AddDays(deadlineOffsetDays), realCalendar: true);

        var response = await s.Service.CompleteEvent(AppRequest(s, tap), new TestServerCallContext());

        Assert.Multiple(() =>
        {
            Assert.That(response.Event.Id, Is.EqualTo(s.ArpId.ToString(CultureInfo.InvariantCulture)));
            Assert.That(response.Event.PlanDayKey,
                Is.EqualTo(s.Deadline.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            Assert.That(response.Event.Completed, Is.True);
        });
    }
}
