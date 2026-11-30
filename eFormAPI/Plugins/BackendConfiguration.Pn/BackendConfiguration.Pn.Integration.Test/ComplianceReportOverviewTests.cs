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

using eFormCore;
using System.Globalization;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NSubstitute;

/// <summary>
/// DB-backed integration coverage for the Oversigt aggregation
/// <see cref="BackendConfigurationComplianceReportService.Overview"/>
/// (<c>POST api/backend-configuration-pn/compliance-report/overview</c>) — issue #1162 §6.
///
/// <para>
/// The ten maths cases of the prototype suite
/// (<c>lorem-ipsum/kalender/tests/compliance-overview.test.js</c>, the
/// <c>buildCompanySummaries</c> group: <c>:12 :21 :35 :43 :54 :68 :80 :88 :92 :101</c>)
/// are ported here — all but <c>:35</c> ("a company with no cases produces no row"),
/// which #1278 deliberately reverses for a page no filter has narrowed. The other fourteen of its twenty-four cases are sorting,
/// formatting, banding and rendering — client-side presentation, and #1164's, not this
/// fixture's.
/// </para>
///
/// <para>
/// The other cases have no prototype counterpart and are added here: the rounding MIDPOINT
/// (which the prototype cannot express, because JS has only one rounding mode), the
/// unparseable-date branch, "status is genuinely ignored", the two soft-removed
/// asymmetries, occurrence-exception flow-through, filter parity with
/// <c>Index</c>, the board/tag/site filters, #1278's three (a filter suppresses
/// the listed-anyway rows, the property filter keeps its own property, and a
/// soft-removed property is never listed), #1325's hidden missed occurrences, and
/// #1374's "a task due today is not a failure yet" with the Copenhagen "today".
/// </para>
///
/// <para>
/// Each <c>TestBaseSetup</c> subclass owns its own MariaDB testcontainer, so this fixture
/// carries its own copies of the seeding helpers rather than sharing
/// <c>ComplianceReportIndexTests</c>'. One differs from that fixture's:
/// <c>SeedAreaAndProperty</c> takes the property name VERBATIM (no GUID suffix), because
/// the documented row order is by <c>PropertyName</c> ordinal and a random suffix would
/// make it unassertable. Per-test cleanup makes the names safe to reuse across tests.
/// </para>
///
/// <para>
/// Seeding invariants, restated because getting one wrong makes a test pass for the wrong
/// reason: a row is DONE iff its backing SDK <c>Case.Status == 100</c>; a soft-removed row
/// that is NOT done is a user-deleted occurrence and reaches no counter; a soft-removed row
/// that IS done still counts. The Overview request model has no <c>Status</c> at all — the
/// candidate set is always built with the <c>all</c> behaviour.
/// </para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceReportOverviewTests : TestBaseSetup
{
    // Monotonically-increasing counter for SDK Site MicrotingUid uniqueness across the whole
    // fixture's lifetime (the container/database is reused across every [Test] method).
    private int _uidCounter = 960_000;

    [SetUp]
    public async Task CleanCalendarTables()
    {
        // FK-safe cleanup (children before parents) so each test starts fresh. Because every
        // Compliance row in the database is one this fixture seeded, the aggregation can be
        // asserted as absolute numbers rather than filtered down to "our" rows.
        BackendConfigurationPnDbContext!.CalendarOccurrenceExceptionSites.RemoveRange(
            BackendConfigurationPnDbContext.CalendarOccurrenceExceptionSites);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.CalendarOccurrenceExceptions.RemoveRange(
            BackendConfigurationPnDbContext.CalendarOccurrenceExceptions);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.PlanningSites.RemoveRange(
            BackendConfigurationPnDbContext.PlanningSites);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AreaRulePlanningTags.RemoveRange(
            BackendConfigurationPnDbContext.AreaRulePlanningTags);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.Compliances.RemoveRange(
            BackendConfigurationPnDbContext.Compliances);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.CalendarConfigurations.RemoveRange(
            BackendConfigurationPnDbContext.CalendarConfigurations);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.CalendarBoards.RemoveRange(
            BackendConfigurationPnDbContext.CalendarBoards);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AreaRulePlannings.RemoveRange(
            BackendConfigurationPnDbContext.AreaRulePlannings);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AreaRuleTranslations.RemoveRange(
            BackendConfigurationPnDbContext.AreaRuleTranslations);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AreaRules.RemoveRange(
            BackendConfigurationPnDbContext.AreaRules);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.Areas.RemoveRange(
            BackendConfigurationPnDbContext.Areas);
        BackendConfigurationPnDbContext.Properties.RemoveRange(
            BackendConfigurationPnDbContext.Properties);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        ItemsPlanningPnDbContext!.Plannings.RemoveRange(
            ItemsPlanningPnDbContext.Plannings);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        ItemsPlanningPnDbContext.PlanningTags.RemoveRange(
            ItemsPlanningPnDbContext.PlanningTags);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        MicrotingDbContext!.Cases.RemoveRange(MicrotingDbContext.Cases);
        await MicrotingDbContext.SaveChangesAsync();
    }

    /// <summary>The REAL service under test — same wiring as ComplianceReportIndexTests.</summary>
    private BackendConfigurationComplianceReportService BuildService(Core core)
    {
        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(1);
        userService.GetCurrentUserLanguage().Returns(Task.FromResult(
            new Language { Id = 1, Name = "English", LanguageCode = "en-US" }));

        // Completion is read off the backing SDK Case, so the core must be the real one.
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));

        return new BackendConfigurationComplianceReportService(
            new BackendConfigurationLocalizationService(), userService,
            BackendConfigurationPnDbContext!, coreHelper, ItemsPlanningPnDbContext!,
            TestContextLogger<BackendConfigurationComplianceReportService>.Instance,
            // The real membership service: #1232 made the employee filter and the
            // worker column depend on it, and a substitute would silently answer
            // "no team membership" for every site.
            new WorkerTagMembershipService(coreHelper, BackendConfigurationPnDbContext));
    }

    /// <summary>
    /// The real service with its clock pinned to <paramref name="utcNow"/>, plus the
    /// Copenhagen date the service classifies against at that instant (#1374) — so a
    /// test seeds "today" on the same date the service reads, even across midnight.
    /// </summary>
    private (BackendConfigurationComplianceReportService Service, DateTime Today)
        BuildServiceWithPinnedClock(Core core, DateTime utcNow)
    {
        var service = BuildService(core);
        service.UtcNow = () => utcNow;
        return (service, ComplianceFutureTaskGuard.TodayInCopenhagen(utcNow));
    }

    // ------------------------------------------------------------------
    // Seeding helpers
    // ------------------------------------------------------------------

    private async Task<int> SeedSdkSite(string name)
    {
        var uid = ++_uidCounter;
        var language = await MicrotingDbContext!.Languages.FirstAsync();

        var sdkSite = new Site
        {
            Name = $"{name}-{uid}",
            MicrotingUid = uid,
            LanguageId = language.Id,
            WorkflowState = Constants.WorkflowStates.Created
        };
        await MicrotingDbContext.Sites.AddAsync(sdkSite);
        await MicrotingDbContext.SaveChangesAsync();
        return sdkSite.Id;
    }

    /// <summary>
    /// Seeds an SDK Case. <paramref name="status"/> 100 = completed, anything less = open —
    /// that single column is the ONLY definition of done-ness the aggregation has.
    /// </summary>
    private async Task<int> SeedSdkCase(int status, int? siteId = null)
    {
        siteId ??= await SeedSdkSite("compliance-report-overview-site");

        var sdkCase = new Case
        {
            SiteId = siteId,
            Status = status,
            WorkflowState = Constants.WorkflowStates.Created
        };
        await MicrotingDbContext!.Cases.AddAsync(sdkCase);
        await MicrotingDbContext.SaveChangesAsync();
        return sdkCase.Id;
    }

    /// <summary>
    /// Seeds an Area + Property pair. The property name is used VERBATIM (unlike
    /// ComplianceReportIndexTests, which appends a GUID) so the documented
    /// PropertyName-ordinal row order is assertable.
    /// </summary>
    private async Task<(int AreaId, int PropertyId)> SeedAreaAndProperty(string propertyName)
    {
        var area = new Area
        {
            Type = AreaTypesEnum.Type1, ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.Areas.AddAsync(area);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var property = new Property
        {
            Name = propertyName, ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        return (area.Id, property.Id);
    }

    /// <summary>
    /// Seeds Area→Property→AreaRule(+translation)→Planning→AreaRulePlanning.
    /// Returns (arpId, propertyId, planningId, areaId, areaRuleId).
    /// </summary>
    private async Task<(int ArpId, int PropertyId, int PlanningId, int AreaId, int AreaRuleId)> SeedSeries(
        string propertyName, string title, DateTime startDate, bool complianceEnabled = true)
    {
        var (areaId, propertyId) = await SeedAreaAndProperty(propertyName);
        return await SeedSeriesOnProperty(areaId, propertyId, title, startDate, complianceEnabled);
    }

    /// <summary>
    /// The AreaRule→Planning→AreaRulePlanning half of <see cref="SeedSeries"/> on an
    /// EXISTING area/property — the only way to put two rows on one property on the
    /// same date (see <see cref="SeedCompliance"/>).
    /// </summary>
    private async Task<(int ArpId, int PropertyId, int PlanningId, int AreaId, int AreaRuleId)> SeedSeriesOnProperty(
        int areaId, int propertyId, string title, DateTime startDate, bool complianceEnabled = true)
    {
        var areaRule = new AreaRule
        {
            AreaId = areaId, PropertyId = propertyId, EformId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.AreaRules.AddAsync(areaRule);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var areaRuleTranslation = new AreaRuleTranslation
        {
            AreaRuleId = areaRule.Id, LanguageId = 1, Name = title,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRuleTranslations.AddAsync(areaRuleTranslation);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var planning = new Planning
        {
            Enabled = true, RepeatEvery = 1, RepeatType = RepeatType.Week,
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            DayOfWeek = DayOfWeek.Monday, RelatedEFormId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.Plannings.AddAsync(planning);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var arp = new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id, PropertyId = propertyId, AreaId = areaId,
            ItemPlanningId = planning.Id,
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc), Status = true,
            RepeatType = 2, RepeatEvery = 1, RepeatWeekdaysCsv = "1", DayOfWeek = 1,
            // #1325: a task whose missed occurrences are reported
            ComplianceEnabled = complianceEnabled,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRulePlannings.AddAsync(arp);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        return (arp.Id, propertyId, planning.Id, areaId, areaRule.Id);
    }

    private async Task<int> SeedCalendarConfig(int arpId, int? boardId = null)
    {
        var calConfig = new CalendarConfiguration
        {
            AreaRulePlanningId = arpId, BoardId = boardId, StartHour = 9.0, Duration = 1.0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.CalendarConfigurations.AddAsync(calConfig);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return calConfig.Id;
    }

    private async Task<int> SeedBoard(int propertyId, string name)
    {
        var board = new CalendarBoard
        {
            Name = name, Color = "#112233", PropertyId = propertyId,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.CalendarBoards.AddAsync(board);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return board.Id;
    }

    /// <summary>
    /// Seeds one Compliance row.
    ///
    /// <para>
    /// <b>CONSTRAINT — <c>Compliances</c> is UNIQUE on <c>(PlanningId, Deadline)</c></b>
    /// (<c>IX_Compliances_PlanningId_Deadline</c>, migration
    /// <c>20230703112050_AddingIndexOnCompliancePlanningIdAndDeadline</c> in
    /// eform-backendconfiguration-base). A planning has AT MOST ONE occurrence per deadline
    /// date — including soft-removed ones, because the index does not look at
    /// <c>WorkflowState</c>. Seeding two rows on the same planning with the same deadline
    /// throws <c>MySqlException: Duplicate entry</c> at <c>SaveChangesAsync</c>, so when a
    /// test needs N rows either give them N DISTINCT deadlines inside the requested window,
    /// or call <see cref="SeedSeries"/> again to get a SECOND planning on the same property
    /// (the only way to put two rows on one property on the SAME date).
    /// </para>
    /// </summary>
    private async Task<int> SeedCompliance(
        int planningId, int propertyId, int areaId, DateTime deadline, int sdkCaseId,
        bool removed = false)
    {
        var compliance = new Compliance
        {
            ItemName = "Fallback Item Name",
            PlanningId = planningId,
            PropertyId = propertyId,
            AreaId = areaId,
            Deadline = DateTime.SpecifyKind(deadline, DateTimeKind.Utc),
            StartDate = DateTime.SpecifyKind(deadline.AddDays(-7), DateTimeKind.Utc),
            MicrotingSdkCaseId = sdkCaseId,
            MicrotingSdkeFormId = 0,
            WorkflowState = removed ? Constants.WorkflowStates.Removed : Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.Compliances.AddAsync(compliance);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return compliance.Id;
    }

    private async Task<int> SeedTag(string name)
    {
        var tag = new PlanningTag
        {
            Name = name,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(tag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();
        return tag.Id;
    }

    private async Task SeedArpTag(int arpId, int tagId)
    {
        var arpTag = new AreaRulePlanningTag
        {
            AreaRulePlanningId = arpId, ItemPlanningTagId = tagId,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.AreaRulePlanningTags.AddAsync(arpTag);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    private async Task SeedPlanningSite(int arpId, int siteId, int areaId, int areaRuleId)
    {
        var planningSite = new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PlanningSite
        {
            AreaRulePlanningsId = arpId, SiteId = siteId,
            AreaId = areaId, AreaRuleId = areaRuleId, Status = 33,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.PlanningSites.AddAsync(planningSite);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    private async Task<int> SeedException(
        int arpId, DateTime originalDate, bool isDeleted = false, DateTime? newDate = null)
    {
        var exception = new CalendarOccurrenceException
        {
            AreaRulePlanningId = arpId,
            OriginalDate = DateTime.SpecifyKind(originalDate.Date, DateTimeKind.Utc),
            IsDeleted = isDeleted,
            NewDate = newDate.HasValue ? DateTime.SpecifyKind(newDate.Value.Date, DateTimeKind.Utc) : null,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.CalendarOccurrenceExceptions.AddAsync(exception);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return exception.Id;
    }

    /// <summary>
    /// Request factory. The window straddles today by default so that "future task" and
    /// "overdue" cases are both inside it — a window bounded above by today would make the
    /// future-task tests vacuous.
    /// </summary>
    private static ComplianceReportOverviewRequestModel Request(
        DateTime from, DateTime to, int? propertyId = null,
        List<int>? boardIds = null, List<int>? tagIds = null, List<int>? siteIds = null)
        => new()
        {
            DateFrom = from,
            DateTo = to,
            PropertyId = propertyId,
            BoardIds = boardIds ?? [],
            TagIds = tagIds ?? [],
            SiteIds = siteIds ?? []
        };

    // ==================================================================
    // PORTED — the prototype's buildCompanySummaries group (10 cases)
    // ==================================================================

    /// <summary>
    /// Prototype <c>:12</c> — "empty input gives no rows and zeroed totals", plus
    /// <c>:88</c> — "percent is null rather than NaN when a group has no cases".
    /// Totals must be PRESENT, not null: #1164's empty state renders it.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_EmptyInput_NoRowsAndZeroedTotalsWithNullPercent()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;
        var service = BuildService(core);

        var result = await service.Overview(Request(today.AddDays(-30), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model!.Rows, Is.Empty);
        Assert.That(result.Model.Totals, Is.Not.Null, "Totals is never null, even for an empty result");
        Assert.Multiple(() =>
        {
            Assert.That(result.Model.Totals.Total, Is.Zero);
            Assert.That(result.Model.Totals.Done, Is.Zero);
            Assert.That(result.Model.Totals.Overdue, Is.Zero);
            Assert.That(result.Model.Totals.DueTotal, Is.Zero);
            Assert.That(result.Model.Totals.DueDone, Is.Zero);
            Assert.That(result.Model.Totals.CompliancePct, Is.Null,
                "null, never 0 and never NaN, when nothing has fallen due");
        });
    }

    /// <summary>
    /// Prototype <c>:21</c> — "groups cases by property and counts done". Two properties,
    /// three rows: 1 done + 1 open on the first, 1 done on the second.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_GroupsCasesByPropertyAndCountsDone()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var a = await SeedSeries("Ejendom 1", "T", today.AddDays(-30));
        await SeedCalendarConfig(a.ArpId);
        // Two rows on one planning, so two DISTINCT deadlines (see SeedCompliance). Both are
        // strictly before today, so both are due and neither classification changes.
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-1),
            await SeedSdkCase(100));
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-2),
            await SeedSdkCase(50));

        var b = await SeedSeries("Ejendom 2", "T", today.AddDays(-30));
        await SeedCalendarConfig(b.ArpId);
        await SeedCompliance(b.PlanningId, b.PropertyId, b.AreaId, today.AddDays(-1),
            await SeedSdkCase(100));

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-30), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model!.Rows, Has.Count.EqualTo(2));

        var first = result.Model.Rows.Single(r => r.PropertyId == a.PropertyId);
        Assert.Multiple(() =>
        {
            Assert.That(first.PropertyName, Is.EqualTo("Ejendom 1"));
            Assert.That(first.Total, Is.EqualTo(2));
            Assert.That(first.Done, Is.EqualTo(1));
            Assert.That(first.DueTotal, Is.EqualTo(2));
            Assert.That(first.DueDone, Is.EqualTo(1));
            Assert.That(first.CompliancePct, Is.EqualTo(50));
        });

        var second = result.Model.Rows.Single(r => r.PropertyId == b.PropertyId);
        Assert.Multiple(() =>
        {
            Assert.That(second.Total, Is.EqualTo(1));
            Assert.That(second.Done, Is.EqualTo(1));
            Assert.That(second.CompliancePct, Is.EqualTo(100));
        });
    }

    /// <summary>
    /// #1278 REVERSES the prototype's <c>:35</c> ("a company with no cases produces no
    /// row") for the unfiltered page: Oversigt is a per-property SUMMARY, and a property
    /// whose tasks are simply not due this period must read "0 overdue, no percentage"
    /// rather than vanish from the page while staying selectable in its own property
    /// filter. The prototype's rule survives everywhere it still applies — under a
    /// calendar/tag/employee filter (see
    /// <see cref="ComplianceReportOverview_EmployeeFilter_ListsOnlyPropertiesWithMatchingRows"/>)
    /// and for a soft-removed property.
    ///
    /// <para>
    /// The zeroed row must not disturb the arithmetic: it contributes nothing to Totals,
    /// and its own percentage is null (<c>Percent(0, 0)</c>) — never 0 %, which would read
    /// as "nothing was done".
    /// </para>
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_PropertyWithNoMatchingRows_IsListedWithNoPercentage()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var withRows = await SeedSeries("Ejendom 1", "T", today.AddDays(-30));
        await SeedCalendarConfig(withRows.ArpId);
        await SeedCompliance(withRows.PlanningId, withRows.PropertyId, withRows.AreaId,
            today.AddDays(-1), await SeedSdkCase(100));

        // Fully configured, but every compliance row falls OUTSIDE the requested window.
        var empty = await SeedSeries("Ejendom Tom", "T", today.AddDays(-400));
        await SeedCalendarConfig(empty.ArpId);
        await SeedBoard(empty.PropertyId, "Board");
        await SeedCompliance(empty.PlanningId, empty.PropertyId, empty.AreaId,
            today.AddDays(-365), await SeedSdkCase(50));

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-30), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model!.Rows, Has.Count.EqualTo(2), "both properties are listed");

        var emptyRow = result.Model.Rows.Single(r => r.PropertyId == empty.PropertyId);
        Assert.Multiple(() =>
        {
            Assert.That(emptyRow.PropertyName, Is.EqualTo("Ejendom Tom"));
            Assert.That(emptyRow.Total, Is.Zero);
            Assert.That(emptyRow.Done, Is.Zero);
            Assert.That(emptyRow.Overdue, Is.Zero, "nothing due is not an overdue task");
            Assert.That(emptyRow.DueTotal, Is.Zero);
            Assert.That(emptyRow.DueDone, Is.Zero);
            Assert.That(emptyRow.CompliancePct, Is.Null,
                "null renders as the en dash; 0 would read as 'nothing was done'");
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Model.Totals.Total, Is.EqualTo(1), "Totals count the other property only");
            Assert.That(result.Model.Totals.DueTotal, Is.EqualTo(1));
            Assert.That(result.Model.Totals.DueDone, Is.EqualTo(1));
            Assert.That(result.Model.Totals.CompliancePct, Is.EqualTo(100),
                "a property with nothing due cannot move the weighted total");
        });
    }

    /// <summary>
    /// The listed-anyway rule is for the UNFILTERED page only (#1278). A
    /// calendar/tag/employee filter is the user narrowing the page to what matches them,
    /// and answering an employee filter with properties that worker has nothing to do
    /// with would be noise — so under such a filter the prototype's "no cases, no row"
    /// still holds.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_EmployeeFilter_ListsOnlyPropertiesWithMatchingRows()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var worked = await SeedSeries("Ejendom A", "T", today.AddDays(-60));
        await SeedCalendarConfig(worked.ArpId);
        var siteId = await SeedSdkSite("Site A");
        await SeedPlanningSite(worked.ArpId, siteId, worked.AreaId, worked.AreaRuleId);
        await SeedCompliance(worked.PlanningId, worked.PropertyId, worked.AreaId,
            today.AddDays(-1), await SeedSdkCase(100, siteId));

        // Not this worker's, and with no compliance row at all — so the filtered page
        // has nothing to show for it either way.
        var untouched = await SeedSeries("Ejendom B", "T", today.AddDays(-60));
        await SeedCalendarConfig(untouched.ArpId);

        var service = BuildService(core);
        var from = today.AddDays(-60);
        var to = today.AddDays(30);

        var unfiltered = await service.Overview(Request(from, to));
        Assert.That(unfiltered.Success, Is.True, unfiltered.Message);
        Assert.That(unfiltered.Model!.Rows, Has.Count.EqualTo(2), "unfiltered: both are listed");

        var byEmployee = await service.Overview(Request(from, to, siteIds: [siteId]));
        Assert.That(byEmployee.Success, Is.True, byEmployee.Message);
        Assert.Multiple(() =>
        {
            Assert.That(byEmployee.Model!.Rows, Has.Count.EqualTo(1),
                "the filter narrows the page; no zeroed rows are added back");
            Assert.That(byEmployee.Model.Rows[0].PropertyId, Is.EqualTo(worked.PropertyId));
        });
    }

    /// <summary>
    /// Picking a property in the property filter asks "how is THIS property doing", and
    /// that deserves an answer even when the answer is "nothing due" (#1278) — the one
    /// filter that still lists a property with no matching rows.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_PropertyFilter_ListsThePropertyWithNothingInTheWindow()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var other = await SeedSeries("Ejendom A", "T", today.AddDays(-60));
        await SeedCalendarConfig(other.ArpId);
        await SeedCompliance(other.PlanningId, other.PropertyId, other.AreaId,
            today.AddDays(-1), await SeedSdkCase(100));

        var empty = await SeedSeries("Ejendom Tom", "T", today.AddDays(-400));
        await SeedCalendarConfig(empty.ArpId);

        var service = BuildService(core);
        var result = await service.Overview(
            Request(today.AddDays(-60), today.AddDays(30), propertyId: empty.PropertyId));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.Multiple(() =>
        {
            Assert.That(result.Model!.Rows, Has.Count.EqualTo(1), "the selected property only");
            Assert.That(result.Model.Rows[0].PropertyId, Is.EqualTo(empty.PropertyId));
            Assert.That(result.Model.Rows[0].Total, Is.Zero);
            Assert.That(result.Model.Rows[0].CompliancePct, Is.Null);
        });
    }

    /// <summary>
    /// A soft-removed property is not listed (#1278): the seed uses
    /// <c>GetCommonDictionary</c>'s predicate verbatim, so the page lists at least what
    /// its own property filter offers.
    ///
    /// <para>
    /// It is the SEED side this pins. The property has no candidate rows either, so phase
    /// A would keep it out regardless — which is why the assertion is that no row exists
    /// for it at all, rather than anything about its counters.
    /// </para>
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_SoftRemovedPropertyWithNothingInTheWindow_IsNotListed()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var kept = await SeedSeries("Ejendom A", "T", today.AddDays(-60));
        await SeedCalendarConfig(kept.ArpId);
        await SeedCompliance(kept.PlanningId, kept.PropertyId, kept.AreaId,
            today.AddDays(-1), await SeedSdkCase(100));

        var gone = await SeedSeries("Ejendom Slettet", "T", today.AddDays(-60));
        await SeedCalendarConfig(gone.ArpId);
        await RemoveProperty(gone.PropertyId);

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.Multiple(() =>
        {
            Assert.That(result.Model!.Rows, Has.Count.EqualTo(1));
            Assert.That(result.Model.Rows[0].PropertyId, Is.EqualTo(kept.PropertyId));
        });
    }

    /// <summary>
    /// #1531 — a deleted property keeps its Compliance rows (the property delete never
    /// touches them), and before the fix those rows brought it back: Oversigt grew a row
    /// for it through <c>Aggregate</c>'s lazy branch, and Detaljer listed its occurrences.
    ///
    /// <para>
    /// The removed property is given every kind of row the report reads: an open overdue
    /// occurrence, a completed one, a completed one whose Compliance row is soft-removed
    /// (the history the #1370 rule keeps for a live property), and a live ARP + planning,
    /// so the #1332 projection would list its future occurrences too. None may appear.
    /// A live property with one row proves the endpoints still answer.
    /// </para>
    /// </summary>
    [Test]
    public async Task ComplianceReport_RemovedPropertyWithRowsInTheWindow_IsListedNowhere()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var kept = await SeedSeries("Ejendom A", "T", today.AddDays(-60));
        await SeedCalendarConfig(kept.ArpId);
        await SeedCompliance(kept.PlanningId, kept.PropertyId, kept.AreaId,
            today.AddDays(-1), await SeedSdkCase(50));

        var gone = await SeedSeries("Ejendom B (slettet)", "T", today.AddDays(-60));
        await SeedCalendarConfig(gone.ArpId);
        await SeedCompliance(gone.PlanningId, gone.PropertyId, gone.AreaId,
            today.AddDays(-3), await SeedSdkCase(50));
        await SeedCompliance(gone.PlanningId, gone.PropertyId, gone.AreaId,
            today.AddDays(-10), await SeedSdkCase(100));
        await SeedCompliance(gone.PlanningId, gone.PropertyId, gone.AreaId,
            today.AddDays(-17), await SeedSdkCase(100), removed: true);
        await RemoveProperty(gone.PropertyId);

        var service = BuildService(core);
        var from = today.AddDays(-60);
        var to = today.AddDays(30);

        var overview = await service.Overview(Request(from, to));
        var index = await service.Index(new ComplianceReportRequestModel
        {
            DateFrom = from, DateTo = to, Status = "all", IncludeProjected = true,
            BoardIds = [], TagIds = [], SiteIds = [],
            PageIndex = 0, PageSize = 0
        });

        Assert.That(overview.Success, Is.True, overview.Message);
        Assert.That(index.Success, Is.True, index.Message);
        Assert.Multiple(() =>
        {
            Assert.That(overview.Model!.Rows.Select(r => r.PropertyId),
                Is.EqualTo(new[] { kept.PropertyId }), "Oversigt lists the live property only");
            Assert.That(overview.Model.Totals.Total, Is.EqualTo(1),
                "the removed property's rows reach no total");
            Assert.That(index.Model!.Entities.Where(e => e.PropertyId == gone.PropertyId), Is.Empty,
                "Detaljer lists no occurrence of the removed property, open, done or projected");
            Assert.That(index.Model.Entities.Where(e => e.PropertyId == kept.PropertyId), Is.Not.Empty);
        });
    }

    /// <summary>
    /// #1531 — the property filter cannot reach a removed property either: a stale id
    /// (a bookmarked URL, a dropdown loaded before the delete) answers with nothing.
    /// </summary>
    [Test]
    public async Task ComplianceReport_PropertyFilterOnRemovedProperty_ReturnsNothing()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var gone = await SeedSeries("Ejendom B (slettet)", "T", today.AddDays(-60));
        await SeedCalendarConfig(gone.ArpId);
        await SeedCompliance(gone.PlanningId, gone.PropertyId, gone.AreaId,
            today.AddDays(-3), await SeedSdkCase(50));
        await RemoveProperty(gone.PropertyId);

        var service = BuildService(core);
        var from = today.AddDays(-60);
        var to = today.AddDays(30);

        var overview = await service.Overview(Request(from, to, propertyId: gone.PropertyId));
        var index = await service.Index(new ComplianceReportRequestModel
        {
            DateFrom = from, DateTo = to, Status = "all", IncludeProjected = true,
            PropertyId = gone.PropertyId,
            BoardIds = [], TagIds = [], SiteIds = [],
            PageIndex = 0, PageSize = 0
        });

        Assert.That(overview.Success, Is.True, overview.Message);
        Assert.That(index.Success, Is.True, index.Message);
        Assert.Multiple(() =>
        {
            Assert.That(overview.Model!.Rows, Is.Empty);
            Assert.That(index.Model!.Entities, Is.Empty);
            Assert.That(index.Model.Total, Is.Zero);
        });
    }

    /// <summary>
    /// #1531 — the projection pins a planning's lowest-Id live ARP and only then checks
    /// the property. When that ARP sits on a removed property, the planning projects
    /// nothing: it must not surface under the removed property's name.
    /// </summary>
    [Test]
    public async Task ComplianceReport_ProjectionPinnedOnRemovedPropertyArp_ListsNoFutureRow()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var gone = await SeedSeries("Ejendom B (slettet)", "T", today.AddDays(-60));
        await SeedCalendarConfig(gone.ArpId);
        var (keptAreaId, keptPropertyId) = await SeedAreaAndProperty("Ejendom A");
        var sharedArp = new AreaRulePlanning
        {
            AreaRuleId = gone.AreaRuleId, PropertyId = keptPropertyId, AreaId = keptAreaId,
            ItemPlanningId = gone.PlanningId,
            StartDate = DateTime.SpecifyKind(today.AddDays(-60), DateTimeKind.Utc), Status = true,
            RepeatType = 2, RepeatEvery = 1, RepeatWeekdaysCsv = "1", DayOfWeek = 1,
            ComplianceEnabled = true,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.AreaRulePlannings.AddAsync(sharedArp);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        await SeedCalendarConfig(sharedArp.Id);
        await RemoveProperty(gone.PropertyId);

        var service = BuildService(core);
        var index = await service.Index(new ComplianceReportRequestModel
        {
            DateFrom = today.AddDays(-60), DateTo = today.AddDays(30), Status = "all",
            IncludeProjected = true,
            BoardIds = [], TagIds = [], SiteIds = [],
            PageIndex = 0, PageSize = 0
        });

        Assert.That(index.Success, Is.True, index.Message);
        Assert.That(index.Model!.Entities.Where(e => e.PropertyId == gone.PropertyId), Is.Empty);
    }

    /// <summary>Soft-removes a property the way the property delete does — the property row only.</summary>
    private async Task RemoveProperty(int propertyId)
    {
        var property = await BackendConfigurationPnDbContext!.Properties.FirstAsync(p => p.Id == propertyId);
        property.WorkflowState = Constants.WorkflowStates.Removed;
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    /// <summary>
    /// The other half of the date-window test above: a property whose rows ALL survive
    /// phase A — inside the window, no filter excluding them — and are dropped later, in
    /// phase C. Since #1278 it is LISTED (unfiltered page), but every one of its counters
    /// must read zero: a dropped occurrence reaches no counter, and the zeroed row must
    /// not smuggle one back in.
    ///
    /// <para>
    /// That is what still pins the phase-C drops. A regression that counted the phase-A
    /// candidates instead would give this property Total 2 and an overdue — it cannot
    /// hide behind the row now existing.
    /// </para>
    ///
    /// <para>
    /// Two distinct phase-C drop reasons are used, so the test does not hang off one
    /// branch: an <c>IsDeleted</c> occurrence exception, and the user-deleted-occurrence
    /// rule (soft-removed AND not done).
    /// </para>
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_PropertyWhoseRowsAreAllDroppedInPhaseC_IsListedWithZeroes()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        // Property A — one ordinary open row, so the endpoint cannot pass this test by
        // returning nothing at all.
        var kept = await SeedSeries("Ejendom A", "T", today.AddDays(-60));
        await SeedCalendarConfig(kept.ArpId);
        await SeedCompliance(kept.PlanningId, kept.PropertyId, kept.AreaId,
            today.AddDays(-1), await SeedSdkCase(50));

        // Property B — every row passes phase A (Deadline inside the window, and either
        // non-removed or removed-with-a-case), and every row is dropped in phase C.
        var dropped = await SeedSeries("Ejendom B", "T", today.AddDays(-60));
        await SeedCalendarConfig(dropped.ArpId);

        // Drop reason 1 — occurrence exception with IsDeleted. The row itself is
        // WorkflowState Created, so phase A selects it unconditionally; phase C's
        // "a deleted occurrence is never returned, for ANY status" skip removes it.
        await SeedCompliance(dropped.PlanningId, dropped.PropertyId, dropped.AreaId,
            today.AddDays(-3), await SeedSdkCase(50));
        await SeedException(dropped.ArpId, today.AddDays(-3), isDeleted: true);

        // Drop reason 2 — user-deleted occurrence: soft-removed AND not done. It survives
        // phase A only because MicrotingSdkCaseId > 0 (the removed-but-deployed arm), and
        // is on a DIFFERENT date than the exception above so that the IsDeleted skip
        // cannot be what removes it.
        await SeedCompliance(dropped.PlanningId, dropped.PropertyId, dropped.AreaId,
            today.AddDays(-2), await SeedSdkCase(50), removed: true);

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model!.Rows, Has.Count.EqualTo(2));

        // The zeroed shape itself is spelled out in
        // ComplianceReportOverview_PropertyWithNoMatchingRows_IsListedWithNoPercentage;
        // here it is the phase-C drops that must reach no counter.
        var droppedRow = result.Model.Rows.Single(r => r.PropertyId == dropped.PropertyId);
        Assert.Multiple(() =>
        {
            Assert.That(droppedRow.Total, Is.Zero,
                "a phase-C drop reaches NO counter — the row is listed (#1278), never counted");
            Assert.That(droppedRow.Done, Is.Zero);
            Assert.That(droppedRow.Overdue, Is.Zero);
            Assert.That(droppedRow.DueTotal, Is.Zero);
            Assert.That(droppedRow.DueDone, Is.Zero);
            Assert.That(droppedRow.CompliancePct, Is.Null);
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Model.Totals.Total, Is.EqualTo(1), "Totals reflect property A only");
            Assert.That(result.Model.Totals.Done, Is.Zero);
            Assert.That(result.Model.Totals.Overdue, Is.EqualTo(1));
            Assert.That(result.Model.Totals.DueTotal, Is.EqualTo(1));
            Assert.That(result.Model.Totals.DueDone, Is.Zero);
            Assert.That(result.Model.Totals.CompliancePct, Is.Zero);
        });
    }

    /// <summary>
    /// Prototype <c>:43</c> — "overdue counts only incomplete cases dated before today",
    /// with #1374's change to the denominator. Four rows on one property: not-done
    /// yesterday (OVERDUE), not-done tomorrow (not due at all), not-done TODAY (neither
    /// overdue NOR due — a task due today is not a failure until the day is over), and
    /// done the day before yesterday. All four sit on the same planning, so all four need
    /// distinct deadlines (see <see cref="SeedCompliance"/>). The clock is pinned and
    /// "today" is the Copenhagen date the service classifies against.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_OverdueCountsOnlyIncompleteCasesDatedBeforeToday()
    {
        var core = await GetCore();
        var (service, today) = BuildServiceWithPinnedClock(core, DateTime.UtcNow);

        var p = await SeedSeries("Ejendom 1", "T", today.AddDays(-30));
        await SeedCalendarConfig(p.ArpId);
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1),
            await SeedSdkCase(50));
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(1),
            await SeedSdkCase(50));
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today,
            await SeedSdkCase(50));
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-2),
            await SeedSdkCase(100));

        var result = await service.Overview(Request(today.AddDays(-30), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(4));
            Assert.That(row.Overdue, Is.EqualTo(1),
                "only the not-done row dated STRICTLY before today is overdue");
            Assert.That(row.DueTotal, Is.EqualTo(2),
                "yesterday and the day before are due; the open row today and tomorrow are not");
            Assert.That(row.DueDone, Is.EqualTo(1));
            Assert.That(row.Done, Is.EqualTo(1));
            Assert.That(row.CompliancePct, Is.EqualTo(50));
        });
    }

    /// <summary>
    /// Prototype <c>:54</c> — "compliance ignores future tasks: 18 done, 0 overdue,
    /// 1 upcoming is 100 %". The future row raises <c>Total</c> but not <c>DueTotal</c>.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_FutureTasksIgnored_EighteenDoneAndOneUpcomingIsHundredPercent()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom 7", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);
        var siteId = await SeedSdkSite("shared");

        // 18 done rows on ONE planning, so 18 distinct deadlines (see SeedCompliance):
        // yesterday back to 18 days ago. Every one is still strictly before today and inside
        // the -60 window, so all 18 are due-and-done exactly as a single shared date made them.
        for (var i = 0; i < 18; i++)
        {
            await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1 - i),
                await SeedSdkCase(100, siteId));
        }
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(1),
            await SeedSdkCase(50, siteId));

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(19), "the upcoming task still counts in Total");
            Assert.That(row.DueTotal, Is.EqualTo(18), "but not in the denominator");
            Assert.That(row.Overdue, Is.Zero);
            Assert.That(row.CompliancePct, Is.EqualTo(100));
        });
    }

    /// <summary>
    /// Prototype <c>:68</c> — "a future task lowers neither the row nor the totals
    /// percentage". Same shape as <c>:54</c> but asserted on <c>Totals</c> too.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_FutureTask_LowersNeitherRowNorTotalsPercentage()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom 1", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);
        // One done and one open in the past — distinct deadlines, because they share a
        // planning (see SeedCompliance). Both are still due, so DueTotal is 2 and DueDone 1.
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1),
            await SeedSdkCase(100));
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-2),
            await SeedSdkCase(50));
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(1),
            await SeedSdkCase(50));
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(30),
            await SeedSdkCase(50));

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(40)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.Multiple(() =>
        {
            Assert.That(result.Model!.Rows.Single().CompliancePct, Is.EqualTo(50));
            Assert.That(result.Model.Totals.CompliancePct, Is.EqualTo(50));
            Assert.That(result.Model.Totals.Total, Is.EqualTo(4));
            Assert.That(result.Model.Totals.DueTotal, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Prototype <c>:80</c> — "a company with only future tasks has no percentage yet".
    /// <c>DueTotal == 0</c> must give <c>null</c>, NOT 0: a red "0 %" for work that is
    /// simply not due yet would be a lie.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_OnlyFutureTasks_HasNullPercentageNotZero()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom 5", "T", today.AddDays(-30));
        await SeedCalendarConfig(p.ArpId);
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(1),
            await SeedSdkCase(50));

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-30), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(1));
            Assert.That(row.DueTotal, Is.Zero);
            Assert.That(row.Overdue, Is.Zero);
            Assert.That(row.CompliancePct, Is.Null);
            Assert.That(result.Model.Totals.CompliancePct, Is.Null);
        });
    }

    /// <summary>
    /// Prototype <c>:92</c> — "percent rounds half-down at 80.49 to 80". 33 done of 41 due
    /// is 80.4878…, which is 80 under BOTH rounding modes; this case guards the general
    /// path and deliberately does NOT discriminate between banker's and away-from-zero.
    /// The case that does is
    /// <see cref="ComplianceReportOverview_Rounding_OneOfEightDue_IsThirteenNotTwelve"/>.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_Rounding_ThirtyThreeOfFortyOneDue_IsEighty()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom 8", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);
        var siteId = await SeedSdkSite("shared");

        // 41 rows on ONE planning need 41 distinct deadlines (see SeedCompliance): yesterday
        // back to 41 days ago, all inside the -60 window and all strictly before today, so
        // all 41 are due. The exact dates are incidental — only 33-of-41 is the point.
        for (var i = 0; i < 41; i++)
        {
            await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1 - i),
                await SeedSdkCase(i < 33 ? 100 : 50, siteId));
        }

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.DueTotal, Is.EqualTo(41));
            Assert.That(row.DueDone, Is.EqualTo(33));
            Assert.That(row.CompliancePct, Is.EqualTo(80));
        });
    }

    /// <summary>
    /// Prototype <c>:101</c> — "total percent is weighted, not an average of row percents".
    /// One property at 1/1 (100 %) and one at 0/100 (0 %). The weighted answer is
    /// 1/101 → <b>1</b>. An average of the two row percentages would give 50 — wrong by a
    /// factor of 50, and the single most seductive way to get this endpoint wrong.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_TotalsAreWeighted_NotAnAverageOfRowPercentages()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var a = await SeedSeries("Ejendom 1", "T", today.AddDays(-110));
        await SeedCalendarConfig(a.ArpId);
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-1),
            await SeedSdkCase(100));

        var b = await SeedSeries("Ejendom 2", "T", today.AddDays(-110));
        await SeedCalendarConfig(b.ArpId);
        var siteId = await SeedSdkSite("shared");
        // 100 rows on ONE planning need 100 distinct deadlines (see SeedCompliance):
        // yesterday back to 100 days ago. The window below is widened to -110 so every one of
        // them is still inside it, and every one is still strictly before today, so property
        // B is still 0-of-100 due.
        for (var i = 0; i < 100; i++)
        {
            await SeedCompliance(b.PlanningId, b.PropertyId, b.AreaId, today.AddDays(-1 - i),
                await SeedSdkCase(50, siteId));
        }

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-110), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.Multiple(() =>
        {
            Assert.That(result.Model!.Rows.Single(r => r.PropertyId == a.PropertyId).CompliancePct,
                Is.EqualTo(100));
            Assert.That(result.Model.Rows.Single(r => r.PropertyId == b.PropertyId).CompliancePct,
                Is.EqualTo(0), "0 %, not null — these ARE due, they are just not done");
            Assert.That(result.Model.Totals.DueDone, Is.EqualTo(1));
            Assert.That(result.Model.Totals.DueTotal, Is.EqualTo(101));
            Assert.That(result.Model.Totals.CompliancePct, Is.EqualTo(1),
                "weighted 1/101 → 1; an average of 100 and 0 would give 50");
        });
    }

    // ==================================================================
    // NEW — no prototype counterpart (#1162 §6 "Add these")
    // ==================================================================

    /// <summary>
    /// The rounding MIDPOINT the prototype cannot express, because JS has only one rounding
    /// mode. 1 done of 8 due is exactly 12.5: <c>Math.Round(12.5)</c> is <b>12</b>
    /// (banker's, C#'s default and WRONG here) and
    /// <c>Math.Round(12.5, MidpointRounding.AwayFromZero)</c> is <b>13</b> — which is what
    /// JS <c>Math.round(12.5)</c> gives. This test fails the instant somebody drops the
    /// <c>MidpointRounding</c> argument; the 33/41 test does not.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_Rounding_OneOfEightDue_IsThirteenNotTwelve()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom Midpoint", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);
        var siteId = await SeedSdkSite("shared");

        // 8 rows on ONE planning need 8 distinct deadlines (see SeedCompliance): yesterday
        // back to 8 days ago, all inside the -60 window and all strictly before today, so all
        // 8 are due and exactly 1 is done — 12.5 %, which is the whole point.
        for (var i = 0; i < 8; i++)
        {
            await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1 - i),
                await SeedSdkCase(i < 1 ? 100 : 50, siteId));
        }

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.DueDone, Is.EqualTo(1));
            Assert.That(row.DueTotal, Is.EqualTo(8));
            Assert.That(row.CompliancePct, Is.EqualTo(13),
                "12.5 rounds AWAY FROM ZERO (JS Math.round), not to even");
            Assert.That(result.Model.Totals.CompliancePct, Is.EqualTo(13),
                "the totals row uses the same rounding");
        });
    }

    /// <summary>
    /// An unparseable <c>TaskDate</c> counts as DUE but is NOT overdue, and does not throw.
    ///
    /// <para>
    /// This is the prototype's NaN branch (<c>compliance-overview.js:15-20</c>, <c>:50</c>):
    /// <c>!(NaN &gt; today)</c> is true, so the row stays in the denominator rather than
    /// silently vanishing from it, while <c>NaN &lt; today</c> is false, so it is not
    /// overdue. The asymmetry is deliberate.
    /// </para>
    ///
    /// <para>
    /// It is asserted against the pure aggregation entry point rather than through the
    /// database, because the database CANNOT produce it: <c>Compliance.Deadline</c> is a
    /// non-nullable <c>DateTime</c>. Being honest about that is the point — the branch is
    /// unreachable from today's schema and exists so the semantics survive a future caller
    /// that feeds the aggregator from a looser source.
    /// </para>
    /// </summary>
    [Test]
    public void ComplianceReportOverview_UnparseableTaskDate_IsDueButNotOverdue()
    {
        var today = new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc);

        var model = BackendConfigurationComplianceReportService.Aggregate(
        [
            new BackendConfigurationComplianceReportService.OverviewCandidate
            {
                PropertyId = 1, PropertyName = "Ejendom 1", TaskDate = "not-a-date", Completed = false
            },
            new BackendConfigurationComplianceReportService.OverviewCandidate
            {
                PropertyId = 1, PropertyName = "Ejendom 1", TaskDate = "2026-08-10", Completed = true
            }
        ], today);

        var row = model.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(2));
            Assert.That(row.DueTotal, Is.EqualTo(2), "an unreadable date stays in the denominator");
            Assert.That(row.DueDone, Is.EqualTo(1));
            Assert.That(row.Overdue, Is.Zero, "but it is NOT overdue — NaN < today is false");
            Assert.That(row.CompliancePct, Is.EqualTo(50));
        });
    }

    /// <summary>
    /// Status is genuinely ignored: the request model has no <c>Status</c> at all, and the
    /// internal candidate builder really runs the <c>all</c> path. 3 done + 2 open on one
    /// property, all due, gives <c>DueTotal == 5</c> and <c>DueDone == 3</c> — if the
    /// builder had defaulted to <c>open</c> this would read 2/0, and to <c>done</c> 3/3.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_StatusIsIgnored_DoneAndOpenAreBothCounted()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom Status", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);
        var siteId = await SeedSdkSite("shared");

        // All five rows share a planning, so all five get distinct deadlines (see
        // SeedCompliance): done on days -1..-3, open on days -4..-5. Every one is still
        // strictly before today, so all five are due and the two open ones are still overdue.
        for (var i = 0; i < 3; i++)
        {
            await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1 - i),
                await SeedSdkCase(100, siteId));
        }
        for (var i = 0; i < 2; i++)
        {
            await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-4 - i),
                await SeedSdkCase(50, siteId));
        }

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(5));
            Assert.That(row.Done, Is.EqualTo(3));
            Assert.That(row.DueTotal, Is.EqualTo(5));
            Assert.That(row.DueDone, Is.EqualTo(3));
            Assert.That(row.Overdue, Is.EqualTo(2));
            Assert.That(row.CompliancePct, Is.EqualTo(60));
        });
    }

    /// <summary>
    /// A user-deleted occurrence — soft-removed AND not done — appears in NO counter:
    /// not <c>Total</c>, not <c>DueTotal</c>, not <c>Overdue</c>. Deleting an occurrence is
    /// not a compliance failure. Mirrors
    /// <c>CalendarComplianceReportTests.GetComplianceReport_UserDeletedRow_NeverReturnedForAnyStatus</c>.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_UserDeletedOccurrence_IsInNoCounter()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom Deleted", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);
        var siteId = await SeedSdkSite("shared");

        // Kept: an ordinary open row, so the property still produces a row to assert on.
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1),
            await SeedSdkCase(50, siteId));
        // Dropped: soft-removed and NOT done. MicrotingSdkCaseId > 0 so it survives phase A
        // and is genuinely rejected by the phase-C rule rather than never being selected.
        // Dated the day before the kept row: the unique index spans soft-removed rows too
        // (see SeedCompliance), and being one more day in the past changes nothing — it
        // would have been overdue on either date, and it reaches no counter regardless.
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-2),
            await SeedSdkCase(50, siteId), removed: true);

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(1), "the user-deleted occurrence is not in Total");
            Assert.That(row.DueTotal, Is.EqualTo(1), "nor in the denominator");
            Assert.That(row.Overdue, Is.EqualTo(1), "nor does it add a second overdue");
            Assert.That(row.CompliancePct, Is.Zero);
        });
    }

    /// <summary>
    /// The other half of the soft-removed asymmetry (#1161 §6): a COMPLETED occurrence is
    /// soft-removed but keeps its <c>MicrotingSdkCaseId</c>, and it DOES count — in
    /// <c>Total</c>, <c>Done</c>, <c>DueTotal</c> and <c>DueDone</c>.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_CompletedSoftRemovedOccurrence_IsCounted()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom SoftRemovedDone", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);

        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1),
            await SeedSdkCase(100), removed: true);

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(1));
            Assert.That(row.Done, Is.EqualTo(1));
            Assert.That(row.DueTotal, Is.EqualTo(1));
            Assert.That(row.DueDone, Is.EqualTo(1));
            Assert.That(row.Overdue, Is.Zero);
            Assert.That(row.CompliancePct, Is.EqualTo(100));
        });
    }

    /// <summary>
    /// The highest-value new case: <c>CalendarOccurrenceException</c> handling flows through
    /// the SHARED candidate builder into the aggregation. Two exceptions on one property —
    /// an <c>IsDeleted</c> that removes its row from every counter, and a <c>NewDate</c>
    /// that moves a row from yesterday to tomorrow, flipping it from overdue to not-yet-due.
    /// If the aggregation had its own copy of the candidate set, this is the test that
    /// catches it.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_OccurrenceExceptions_FlowThroughTheSharedBuilder()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var p = await SeedSeries("Ejendom Exceptions", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);
        var siteId = await SeedSdkSite("shared");

        // Kept as-is: not done, yesterday → overdue.
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1),
            await SeedSdkCase(50, siteId));
        // Deleted occurrence (dated 3 days ago) → in no counter at all.
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-3),
            await SeedSdkCase(50, siteId));
        await SeedException(p.ArpId, today.AddDays(-3), isDeleted: true);
        // Moved occurrence: originally 2 days ago (overdue), relocated to tomorrow →
        // neither overdue nor due.
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-2),
            await SeedSdkCase(50, siteId));
        await SeedException(p.ArpId, today.AddDays(-2), newDate: today.AddDays(1));

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(2), "the deleted occurrence is gone entirely");
            Assert.That(row.Overdue, Is.EqualTo(1),
                "the moved occurrence is no longer overdue — it is now dated tomorrow");
            Assert.That(row.DueTotal, Is.EqualTo(1), "and it is no longer due either");
            Assert.That(row.DueDone, Is.Zero);
            Assert.That(row.CompliancePct, Is.Zero);
        });
    }

    /// <summary>
    /// Filter parity with <see cref="BackendConfigurationComplianceReportService.Index"/>:
    /// for the same filters, <c>Overview</c>'s <c>Totals.Total</c> equals <c>Index</c>'s
    /// <c>Total</c> at <c>Status = "all"</c>. This is the single assertion guarding against
    /// the two paths drifting — the failure mode being a customer reporting that Oversigt
    /// says 84 % while Detaljer lists a different number of rows for the same filters.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_FilterParityWithIndex_TotalsTotalEqualsIndexTotal()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var a = await SeedSeries("Ejendom A", "T", today.AddDays(-60));
        await SeedCalendarConfig(a.ArpId);
        var b = await SeedSeries("Ejendom B", "T", today.AddDays(-60));
        await SeedCalendarConfig(b.ArpId);
        var siteId = await SeedSdkSite("shared");

        // A spread that exercises every phase-C branch at once: done, open, future,
        // soft-removed-and-done (counted), soft-removed-and-open (dropped), deleted
        // occurrence (dropped) and a moved one. Every row on planning A gets its own
        // deadline (-1, -2, +2, -4, -5, -6, -7) because they share a planning — see
        // SeedCompliance. Property B's single row can stay on -1: a different planning.
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-1),
            await SeedSdkCase(100, siteId));
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-2),
            await SeedSdkCase(50, siteId));
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(2),
            await SeedSdkCase(50, siteId));
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-4),
            await SeedSdkCase(100, siteId), removed: true);
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-5),
            await SeedSdkCase(50, siteId), removed: true);
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-6),
            await SeedSdkCase(50, siteId));
        await SeedException(a.ArpId, today.AddDays(-6), isDeleted: true);
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-7),
            await SeedSdkCase(50, siteId));
        await SeedException(a.ArpId, today.AddDays(-7), newDate: today.AddDays(3));
        await SeedCompliance(b.PlanningId, b.PropertyId, b.AreaId, today.AddDays(-1),
            await SeedSdkCase(50, siteId));

        var service = BuildService(core);
        var from = today.AddDays(-60);
        var to = today.AddDays(30);

        var overview = await service.Overview(Request(from, to));
        var index = await service.Index(new ComplianceReportRequestModel
        {
            DateFrom = from, DateTo = to, Status = "all",
            BoardIds = [], TagIds = [], SiteIds = [],
            PageIndex = 0, PageSize = 0
        });

        Assert.That(overview.Success, Is.True, overview.Message);
        Assert.That(index.Success, Is.True, index.Message);
        Assert.Multiple(() =>
        {
            Assert.That(overview.Model!.Totals.Total, Is.EqualTo(index.Model!.Total),
                "Overview and Index must count the same rows for the same filters");
            Assert.That(overview.Model.Totals.Done,
                Is.EqualTo(index.Model.Entities.Count(e => e.Completed)));
            Assert.That(overview.Model.Rows.Sum(r => r.Total), Is.EqualTo(index.Model.Total),
                "and the per-property rows must partition that same set");
        });
    }

    /// <summary>
    /// The board, tag and site filters apply. A silently-ignored filter here would be
    /// invisible on screen — the percentage would just be quietly computed over the wrong
    /// set — so each gets an assertion.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_BoardTagAndSiteFilters_Apply()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        // Property A: board X, tag T, site S — the row that must survive every filter.
        var a = await SeedSeries("Ejendom A", "T", today.AddDays(-60));
        var boardA = await SeedBoard(a.PropertyId, "Board A");
        await SeedCalendarConfig(a.ArpId, boardA);
        var tagA = await SeedTag("Tag A");
        await SeedArpTag(a.ArpId, tagA);
        var siteA = await SeedSdkSite("Site A");
        await SeedPlanningSite(a.ArpId, siteA, a.AreaId, a.AreaRuleId);
        await SeedCompliance(a.PlanningId, a.PropertyId, a.AreaId, today.AddDays(-1),
            await SeedSdkCase(100, siteA));

        // Property B: a different board, tag and site — filtered out by each in turn.
        var b = await SeedSeries("Ejendom B", "T", today.AddDays(-60));
        var boardB = await SeedBoard(b.PropertyId, "Board B");
        await SeedCalendarConfig(b.ArpId, boardB);
        var tagB = await SeedTag("Tag B");
        await SeedArpTag(b.ArpId, tagB);
        var siteB = await SeedSdkSite("Site B");
        await SeedPlanningSite(b.ArpId, siteB, b.AreaId, b.AreaRuleId);
        await SeedCompliance(b.PlanningId, b.PropertyId, b.AreaId, today.AddDays(-1),
            await SeedSdkCase(50, siteB));

        var service = BuildService(core);
        var from = today.AddDays(-60);
        var to = today.AddDays(30);

        var unfiltered = await service.Overview(Request(from, to));
        Assert.That(unfiltered.Success, Is.True, unfiltered.Message);
        Assert.That(unfiltered.Model!.Rows, Has.Count.EqualTo(2), "baseline: both properties");

        var byBoard = await service.Overview(Request(from, to, boardIds: [boardA]));
        Assert.That(byBoard.Success, Is.True, byBoard.Message);
        Assert.Multiple(() =>
        {
            Assert.That(byBoard.Model!.Rows, Has.Count.EqualTo(1));
            Assert.That(byBoard.Model.Rows[0].PropertyId, Is.EqualTo(a.PropertyId));
            Assert.That(byBoard.Model.Totals.Total, Is.EqualTo(1));
        });

        var byTag = await service.Overview(Request(from, to, tagIds: [tagA]));
        Assert.That(byTag.Success, Is.True, byTag.Message);
        Assert.Multiple(() =>
        {
            Assert.That(byTag.Model!.Rows, Has.Count.EqualTo(1));
            Assert.That(byTag.Model.Rows[0].PropertyId, Is.EqualTo(a.PropertyId));
        });

        var bySite = await service.Overview(Request(from, to, siteIds: [siteA]));
        Assert.That(bySite.Success, Is.True, bySite.Message);
        Assert.Multiple(() =>
        {
            Assert.That(bySite.Model!.Rows, Has.Count.EqualTo(1));
            Assert.That(bySite.Model.Rows[0].PropertyId, Is.EqualTo(a.PropertyId));
        });

        var byProperty = await service.Overview(Request(from, to, propertyId: b.PropertyId));
        Assert.That(byProperty.Success, Is.True, byProperty.Message);
        Assert.Multiple(() =>
        {
            Assert.That(byProperty.Model!.Rows, Has.Count.EqualTo(1));
            Assert.That(byProperty.Model.Rows[0].PropertyId, Is.EqualTo(b.PropertyId));
            Assert.That(byProperty.Model.Rows[0].CompliancePct, Is.Zero);
        });
    }

    /// <summary>
    /// The documented default order: <c>PropertyName</c> ascending, ORDINAL. Ordinal, not
    /// culture-aware — "Zulu" sorts before "alpha" because uppercase letters precede
    /// lowercase ones in the code-point order. #1164 re-sorts client-side; this order exists
    /// so the response is reproducible in CI.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_RowsAreOrderedByPropertyNameOrdinalAscending()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        foreach (var name in new[] { "alpha", "Zulu", "Alpha" })
        {
            var p = await SeedSeries(name, "T", today.AddDays(-60));
            await SeedCalendarConfig(p.ArpId);
            await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1),
                await SeedSdkCase(100));
        }

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model!.Rows.Select(r => r.PropertyName).ToList(),
            Is.EqualTo(new List<string> { "Alpha", "Zulu", "alpha" }),
            "ordinal: 'Zulu' precedes 'alpha'");
        Assert.Multiple(() =>
        {
            Assert.That(result.Model.Totals.PropertyId, Is.Zero, "the totals row carries no property");
            Assert.That(result.Model.Totals.PropertyName, Is.Null,
                "and no label — #1164 supplies 'I alt'; the API carries no Danish");
        });
    }

    // ==================================================================
    // #1325 — HIDDEN OVERDUE ("Overskredet opgave vises ikke i app")
    // ==================================================================

    /// <summary>
    /// #1325: a property whose only task has <c>ComplianceEnabled = false</c> and missed
    /// yesterday's occurrence reports no overdue and has nothing due — the missed occurrence
    /// counts nowhere. A twin property with <c>ComplianceEnabled = true</c> and the same
    /// missed occurrence is still overdue and still due.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_ComplianceDisabledTask_MissedOccurrenceIsNotOverdueNorDue()
    {
        var core = await GetCore();
        var today = DateTime.UtcNow.Date;

        var hidden = await SeedSeries("Property A", "T", today.AddDays(-30), complianceEnabled: false);
        await SeedCalendarConfig(hidden.ArpId);
        await SeedCompliance(hidden.PlanningId, hidden.PropertyId, hidden.AreaId,
            today.AddDays(-1), await SeedSdkCase(33));

        var reported = await SeedSeries("Property B", "T", today.AddDays(-30), complianceEnabled: true);
        await SeedCalendarConfig(reported.ArpId);
        await SeedCompliance(reported.PlanningId, reported.PropertyId, reported.AreaId,
            today.AddDays(-1), await SeedSdkCase(33));

        var service = BuildService(core);
        var result = await service.Overview(Request(today.AddDays(-30), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var hiddenRow = result.Model!.Rows.SingleOrDefault(r => r.PropertyId == hidden.PropertyId);
        var reportedRow = result.Model.Rows.Single(r => r.PropertyId == reported.PropertyId);

        // The property may still be listed (#1278 lists every live property), but the
        // missed occurrence must reach no counter.
        Assert.Multiple(() =>
        {
            Assert.That(hiddenRow?.Overdue ?? 0, Is.Zero,
                "a missed occurrence of a ComplianceEnabled=false task is not overdue");
            Assert.That(hiddenRow?.DueTotal ?? 0, Is.Zero,
                "and it is not in the due denominator either");
            Assert.That(hiddenRow?.Total ?? 0, Is.Zero);
            Assert.That(hiddenRow?.CompliancePct, Is.Null,
                "nothing has fallen due, so there is no percentage");
        });

        Assert.Multiple(() =>
        {
            Assert.That(reportedRow.Overdue, Is.EqualTo(1),
                "the ComplianceEnabled=true twin is still overdue");
            Assert.That(reportedRow.DueTotal, Is.EqualTo(1));
            Assert.That(reportedRow.CompliancePct, Is.Zero);
            Assert.That(result.Model.Totals.Overdue, Is.EqualTo(1), "only the twin reaches the totals");
            Assert.That(result.Model.Totals.DueTotal, Is.EqualTo(1));
        });
    }

    // ==================================================================
    // #1374 — 0 OVERDUE IS 100 %: a task due today is not a failure yet
    // ==================================================================

    private static BackendConfigurationComplianceReportService.OverviewCandidate Candidate(
        int propertyId, DateTime taskDate, bool completed)
        => new()
        {
            PropertyId = propertyId,
            PropertyName = $"Ejendom {propertyId}",
            TaskDate = taskDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Completed = completed
        };

    /// <summary>
    /// #1374, the customer's case through the database: 5 past tasks all completed and
    /// 2 tasks due today not yet completed. Overskredet 0 must give 100 %, not 71 %.
    /// The five past rows share a planning (distinct deadlines); the two open rows dated
    /// today need a second and third planning on the same property, because the unique
    /// index is on (PlanningId, Deadline) — see <see cref="SeedCompliance"/>.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_ZeroOverdueWithOpenTasksDueToday_IsHundredPercent()
    {
        var core = await GetCore();
        var (service, today) = BuildServiceWithPinnedClock(core, DateTime.UtcNow);

        var p = await SeedSeries("Ejendom A", "T", today.AddDays(-60));
        await SeedCalendarConfig(p.ArpId);
        for (var i = 0; i < 5; i++)
        {
            await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-1 - i),
                await SeedSdkCase(100));
        }

        for (var i = 0; i < 2; i++)
        {
            var dueToday = await SeedSeriesOnProperty(p.AreaId, p.PropertyId, $"T{i + 2}", today.AddDays(-60));
            await SeedCalendarConfig(dueToday.ArpId);
            await SeedCompliance(dueToday.PlanningId, p.PropertyId, p.AreaId, today, await SeedSdkCase(50));
        }

        var result = await service.Overview(Request(today.AddDays(-60), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single(r => r.PropertyId == p.PropertyId);
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(7), "the two open tasks today are still in Total");
            Assert.That(row.Overdue, Is.Zero);
            Assert.That(row.DueTotal, Is.EqualTo(5), "but not in the denominator");
            Assert.That(row.DueDone, Is.EqualTo(5));
            Assert.That(row.CompliancePct, Is.EqualTo(100), "0 overdue gives 100 %");
            Assert.That(result.Model.Totals.CompliancePct, Is.EqualTo(100));
        });
    }

    /// <summary>
    /// #1374 + the Copenhagen "today": at 23:30 UTC it is already the next day in
    /// Copenhagen (00:30 or 01:30). An open task dated the Danish today is not due and
    /// not overdue; an open task dated the UTC date — the Danish yesterday — IS overdue.
    /// Under the old UTC "today" both answers were the other way round.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_TodayIsTheCopenhagenDate_AcrossUtcMidnight()
    {
        var core = await GetCore();
        var utcNow = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddHours(23).AddMinutes(30), DateTimeKind.Utc);
        var (service, today) = BuildServiceWithPinnedClock(core, utcNow);
        Assert.That(today, Is.EqualTo(utcNow.Date.AddDays(1)),
            "precondition: Copenhagen is already on the next date at 23:30 UTC");

        var p = await SeedSeries("Ejendom A", "T", today.AddDays(-30));
        await SeedCalendarConfig(p.ArpId);
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today, await SeedSdkCase(50));
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, utcNow.Date, await SeedSdkCase(50));
        await SeedCompliance(p.PlanningId, p.PropertyId, p.AreaId, today.AddDays(-2), await SeedSdkCase(100));

        var result = await service.Overview(Request(today.AddDays(-30), today.AddDays(30)));

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model!.Rows.Single(r => r.PropertyId == p.PropertyId);
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(3));
            Assert.That(row.Overdue, Is.EqualTo(1), "the UTC-dated row is the Danish yesterday: overdue");
            Assert.That(row.DueTotal, Is.EqualTo(2), "the open row dated the Danish today is not due");
            Assert.That(row.DueDone, Is.EqualTo(1));
            Assert.That(row.CompliancePct, Is.EqualTo(50));
        });
    }

    /// <summary>
    /// #1374 + #1325: Oversigt and Detaljer hide the SAME missed occurrences across UTC
    /// midnight. At 23:30 UTC an open row dated the UTC date is the Danish yesterday, so a
    /// task that hides missed occurrences hides it in both views. Before #1374 Detaljer
    /// used the UTC date and still listed it while Oversigt did not.
    /// </summary>
    [Test]
    public async Task ComplianceReportOverview_HiddenOverdueAcrossUtcMidnight_AgreesWithIndex()
    {
        var core = await GetCore();
        var utcNow = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddHours(23).AddMinutes(30), DateTimeKind.Utc);
        var (service, today) = BuildServiceWithPinnedClock(core, utcNow);

        var hidden = await SeedSeries("Ejendom A", "T", today.AddDays(-30), complianceEnabled: false);
        await SeedCalendarConfig(hidden.ArpId);
        await SeedCompliance(hidden.PlanningId, hidden.PropertyId, hidden.AreaId,
            utcNow.Date, await SeedSdkCase(50));
        var reported = await SeedSeries("Ejendom B", "T", today.AddDays(-30));
        await SeedCalendarConfig(reported.ArpId);
        var keptId = await SeedCompliance(reported.PlanningId, reported.PropertyId, reported.AreaId,
            utcNow.Date, await SeedSdkCase(50));

        var from = today.AddDays(-30);
        var to = today.AddDays(30);
        var overview = await service.Overview(Request(from, to));
        var index = await service.Index(new ComplianceReportRequestModel
        {
            DateFrom = from, DateTo = to, Status = "all",
            BoardIds = [], TagIds = [], SiteIds = [],
            PageIndex = 0, PageSize = 0
        });

        Assert.That(overview.Success, Is.True, overview.Message);
        Assert.That(index.Success, Is.True, index.Message);
        Assert.Multiple(() =>
        {
            Assert.That(index.Model!.Entities.Select(e => e.ComplianceId),
                Is.EqualTo(new[] { keptId }), "Detaljer hides the Danish-yesterday row of the hiding task");
            Assert.That(overview.Model!.Totals.Total, Is.EqualTo(index.Model.Total),
                "Oversigt and Detaljer count the same rows across UTC midnight");
            Assert.That(overview.Model.Totals.Overdue, Is.EqualTo(1),
                "the reporting task's row is the Danish yesterday: overdue");
        });
    }

    /// <summary>
    /// #1374, the rule on the pure aggregation: a task dated today counts in the
    /// denominator only once it is completed.
    /// </summary>
    [Test]
    public void ComplianceReportOverview_Aggregate_CompletedTodayCountsOpenTodayDoesNot()
    {
        var today = new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc);

        var model = BackendConfigurationComplianceReportService.Aggregate(
        [
            Candidate(1, today.AddDays(-1), completed: true),
            Candidate(1, today, completed: true),
            Candidate(1, today, completed: false)
        ], today);

        var row = model.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Total, Is.EqualTo(3));
            Assert.That(row.Done, Is.EqualTo(2));
            Assert.That(row.DueTotal, Is.EqualTo(2), "the completed task today counts; the open one does not");
            Assert.That(row.DueDone, Is.EqualTo(2));
            Assert.That(row.Overdue, Is.Zero);
            Assert.That(row.CompliancePct, Is.EqualTo(100));
        });
    }

    /// <summary>
    /// #1374: with something overdue the percentage still drops — only the open task
    /// dated today is left out. 3 done + 1 overdue in the past, 1 open today: 3 of 4.
    /// </summary>
    [Test]
    public void ComplianceReportOverview_Aggregate_SomeOverdue_OpenTodayStaysOutOfTheDenominator()
    {
        var today = new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc);

        var model = BackendConfigurationComplianceReportService.Aggregate(
        [
            Candidate(1, today.AddDays(-1), completed: true),
            Candidate(1, today.AddDays(-2), completed: true),
            Candidate(1, today.AddDays(-3), completed: true),
            Candidate(1, today.AddDays(-4), completed: false),
            Candidate(1, today, completed: false)
        ], today);

        var row = model.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Overdue, Is.EqualTo(1));
            Assert.That(row.DueTotal, Is.EqualTo(4));
            Assert.That(row.DueDone, Is.EqualTo(3));
            Assert.That(row.CompliancePct, Is.EqualTo(75));
        });
    }

    /// <summary>
    /// #1374 edge cases where nothing has fallen due: a property with no tasks at all,
    /// and one whose only task is open and dated today. Both have no percentage —
    /// <c>null</c>, rendered "–" — never 0 %.
    /// </summary>
    [Test]
    public void ComplianceReportOverview_Aggregate_NothingDue_HasNoPercentage()
    {
        var today = new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc);

        var model = BackendConfigurationComplianceReportService.Aggregate(
            [Candidate(2, today, completed: false)], today,
            new Dictionary<int, string> { [1] = "Ejendom 1", [2] = "Ejendom 2" });

        var noTasks = model.Rows.Single(r => r.PropertyId == 1);
        var openToday = model.Rows.Single(r => r.PropertyId == 2);
        Assert.Multiple(() =>
        {
            Assert.That(noTasks.Total, Is.Zero);
            Assert.That(noTasks.CompliancePct, Is.Null, "no tasks at all: no percentage");
            Assert.That(openToday.Total, Is.EqualTo(1));
            Assert.That(openToday.Overdue, Is.Zero);
            Assert.That(openToday.DueTotal, Is.Zero);
            Assert.That(openToday.CompliancePct, Is.Null, "an open task today is not due yet");
            Assert.That(model.Totals.CompliancePct, Is.Null);
        });
    }

    /// <summary>
    /// #1374: the totals row stays WEIGHTED under the new rule. Property 1 is the
    /// customer's case (5 done in the past, 2 open today → 5/5); property 2 has 1 done
    /// and 1 overdue in the past plus 1 open today (→ 1/2). Totals: 6 of 7 = 86 %, not
    /// the average of 100 % and 50 %.
    /// </summary>
    [Test]
    public void ComplianceReportOverview_Aggregate_TotalsStayWeighted()
    {
        var today = new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc);

        var candidates = Enumerable.Range(1, 5)
            .Select(i => Candidate(1, today.AddDays(-i), completed: true))
            .Concat(
            [
                Candidate(1, today, completed: false),
                Candidate(1, today, completed: false),
                Candidate(2, today.AddDays(-1), completed: true),
                Candidate(2, today.AddDays(-2), completed: false),
                Candidate(2, today, completed: false)
            ]);

        var model = BackendConfigurationComplianceReportService.Aggregate(candidates, today);

        Assert.Multiple(() =>
        {
            Assert.That(model.Rows.Single(r => r.PropertyId == 1).CompliancePct, Is.EqualTo(100));
            Assert.That(model.Rows.Single(r => r.PropertyId == 2).CompliancePct, Is.EqualTo(50));
            Assert.That(model.Totals.Total, Is.EqualTo(10));
            Assert.That(model.Totals.Overdue, Is.EqualTo(1));
            Assert.That(model.Totals.DueTotal, Is.EqualTo(7));
            Assert.That(model.Totals.DueDone, Is.EqualTo(6));
            Assert.That(model.Totals.CompliancePct, Is.EqualTo(86), "weighted, not (100 + 50) / 2");
        });
    }
}
