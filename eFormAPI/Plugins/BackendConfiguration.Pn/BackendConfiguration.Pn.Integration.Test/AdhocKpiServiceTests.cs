#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// GET adhoc/kpis (spec §16, D1-D4) at 2026-12-10T10:00Z, Europe/Copenhagen: Adhoc counts, the legacy WorkorderCases
/// until the tenant is migrated, every ISO week of the period in onTimeRate, and the leader scope.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocKpiServiceTests : TestBaseSetup
{
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    private int _property;
    private int _otherProperty;
    private int _leader;

    [SetUp]
    public async Task SetUpProperties()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await db.WorkorderCases.ExecuteDeleteAsync();
        await AdhocTestKit.SetAccessEnforcedAsync(db, true);
        await AdhocTestKit.SetSettingAsync(db, AdhocTimeZone.SettingName, "Europe/Copenhagen");
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LegacyMigratedName, "true");
        _leader = AdhocTestKit.NextSiteId();
        _property = await AdhocTestKit.PropertyWithAsync(db, _leader);
        _otherProperty = (await AdhocTestKit.CreatePropertyAsync(db)).Id;
        await AdhocTestKit.MakeLeaderAsync(db, _leader);
    }

    private AdhocKpiService Sut() => new(BackendConfigurationPnDbContext!,
        new AdhocAccessResolver(BackendConfigurationPnDbContext!), new FakeTimeProvider(Now));

    private static AdhocActor Leader(int site) => AdhocActor.WebUser(300 + site, "Jane Doe", false, false, [site]);

    private Task<AdhocKpisModel> KpisAsync(DateOnly? from = null, DateOnly? to = null, int? propertyId = null,
        AdhocActor? actor = null) => Sut().GetKpis(actor ?? AdhocTestKit.Owner(), from, to, propertyId);

    private async Task TaskAsync(AdhocTaskStatus status, bool urgent = false, DateOnly? deadline = null,
        int? deadlineMinutes = null, DateTime? completedAt = null, int? propertyId = null)
    {
        await new AdhocTaskEntity
        {
            Title = "Skift filter", Description = "", PropertyId = propertyId ?? _property, Status = status,
            Urgent = urgent, DeadlineDate = deadline, DeadlineTimeMinutes = deadlineMinutes, CompletedAt = completedAt,
            Completed = status == AdhocTaskStatus.Done, CreatedByUserId = 1, UpdatedByUserId = 1,
        }.Create(BackendConfigurationPnDbContext!);
    }

    private async Task LegacyAsync(CaseStatusesEnum status, string priority = "3", DateTime? updatedAt = null,
        int? propertyId = null)
    {
        var db = BackendConfigurationPnDbContext!;
        var worker = new PropertyWorker
        {
            PropertyId = propertyId ?? _property, WorkerId = AdhocTestKit.NextSiteId(),
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1,
        };
        db.PropertyWorkers.Add(worker);
        await db.SaveChangesAsync();
        var row = new WorkorderCase
        {
            PropertyWorkerId = worker.Id, CaseStatusesEnum = status, Priority = priority, LeadingCase = true,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1,
            CreatedAt = Now.AddDays(-30), UpdatedAt = updatedAt ?? Now.AddDays(-30), CaseInitiated = Now.AddDays(-30),
        };
        db.WorkorderCases.Add(row);
        await db.SaveChangesAsync();
    }

    [Test]
    public async Task Kpis_AdhocOnly_WhenMigrated()
    {
        await TaskAsync(AdhocTaskStatus.New, urgent: true);
        await TaskAsync(AdhocTaskStatus.InProgress);
        await TaskAsync(AdhocTaskStatus.ToDistribute);
        await TaskAsync(AdhocTaskStatus.Done, completedAt: Now.AddDays(-2));
        await LegacyAsync(CaseStatusesEnum.Ongoing, "1");

        var kpis = await KpisAsync();

        Assert.That((kpis.Open, kpis.UrgentOpen, kpis.DoneInPeriod, kpis.DoneLast7Days), Is.EqualTo((2, 1, 1, 1)));
    }

    [Test]
    public async Task Kpis_BothSources_UntilMigrated()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigratedName, null);
        await TaskAsync(AdhocTaskStatus.New, urgent: true);
        await TaskAsync(AdhocTaskStatus.InProgress);
        await LegacyAsync(CaseStatusesEnum.Ongoing);
        await LegacyAsync(CaseStatusesEnum.Awaiting, "1");
        await LegacyAsync(CaseStatusesEnum.NewTask, "1");
        await LegacyAsync(CaseStatusesEnum.Completed, updatedAt: Now.AddDays(-1));

        var kpis = await KpisAsync();

        Assert.That((kpis.Open, kpis.UrgentOpen, kpis.OverdueOpen), Is.EqualTo((4, 2, 0)));
        Assert.That((kpis.DoneInPeriod, kpis.DoneLast7Days), Is.EqualTo((1, 1)));
        Assert.That(kpis.OnTimeRate.Sum(w => w.DoneWithDeadline), Is.Zero, "legacy tasks are never in the on-time weeks");
    }

    [Test]
    public async Task Kpis_Overdue_UsesTheTenantZone()
    {
        // 10:00Z = 11:00 local: 10:30 local today has passed, 11:30 has not; yesterday's whole day has.
        await TaskAsync(AdhocTaskStatus.New, deadline: new DateOnly(2026, 12, 10), deadlineMinutes: 630);
        await TaskAsync(AdhocTaskStatus.New, deadline: new DateOnly(2026, 12, 10), deadlineMinutes: 690);
        await TaskAsync(AdhocTaskStatus.InProgress, deadline: new DateOnly(2026, 12, 9));
        await TaskAsync(AdhocTaskStatus.New, deadline: new DateOnly(2026, 12, 10));
        await TaskAsync(AdhocTaskStatus.Done, deadline: new DateOnly(2026, 12, 1), completedAt: Now.AddDays(-1));

        Assert.That((await KpisAsync()).OverdueOpen, Is.EqualTo(2));
    }

    [Test]
    public async Task Kpis_OnTimeRate_PerIsoWeek_ExcludesNoDeadline()
    {
        // Week 50 (2026-12-07..13): three on time, one late, two without a deadline.
        var deadline = new DateOnly(2026, 12, 9);
        await TaskAsync(AdhocTaskStatus.Done, deadline: deadline, completedAt: new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc));
        await TaskAsync(AdhocTaskStatus.Done, deadline: deadline, completedAt: new DateTime(2026, 12, 9, 21, 0, 0, DateTimeKind.Utc));
        await TaskAsync(AdhocTaskStatus.Done, deadline: deadline, deadlineMinutes: 600,
            completedAt: new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc));
        await TaskAsync(AdhocTaskStatus.Done, deadline: deadline, completedAt: new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc));
        await TaskAsync(AdhocTaskStatus.Done, completedAt: new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc));
        await TaskAsync(AdhocTaskStatus.Done, completedAt: new DateTime(2026, 12, 9, 9, 0, 0, DateTimeKind.Utc));

        var week = (await KpisAsync()).OnTimeRate.Single(w => w.IsoWeek == 50);

        Assert.That((week.IsoYear, week.DoneWithDeadline, week.DoneOnTime), Is.EqualTo((2026, 4, 3)));
    }

    [Test]
    public async Task Kpis_OnTimeRate_ListsEveryWeek_ZerosIncluded()
    {
        await TaskAsync(AdhocTaskStatus.Done, deadline: new DateOnly(2026, 11, 2),
            completedAt: new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc));

        var weeks = (await KpisAsync(new DateOnly(2026, 10, 19), new DateOnly(2026, 12, 10))).OnTimeRate;

        Assert.That(weeks.Select(w => w.IsoWeek), Is.EqualTo(Enumerable.Range(43, 8)));
        Assert.That(weeks.Select(w => w.DoneWithDeadline), Is.EqualTo(new[] { 0, 0, 1, 0, 0, 0, 0, 0 }));
    }

    [Test]
    public async Task Kpis_DefaultWindow_IsEightIsoWeeks()
    {
        var kpis = await KpisAsync();

        Assert.That(kpis.OnTimeRate.Select(w => w.IsoWeek), Is.EqualTo(Enumerable.Range(43, 8)));
    }

    [Test]
    public async Task Kpis_Json_MatchesTheWebModel()
    {
        var json = JsonSerializer.SerializeToElement(await KpisAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.That(json.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[]
        {
            "open", "urgentOpen", "overdueOpen", "doneInPeriod", "doneLast7Days", "onTimeRate", "moduleStatus",
        }));
        Assert.That(json.GetProperty("onTimeRate")[0].EnumerateObject().Select(p => p.Name),
            Is.EquivalentTo(new[] { "isoYear", "isoWeek", "doneWithDeadline", "doneOnTime" }));
    }

    [Test]
    public async Task Kpis_ModuleStatus()
    {
        Assert.That((await KpisAsync()).ModuleStatus, Is.EqualTo("ok"));

        await TaskAsync(AdhocTaskStatus.New);
        Assert.That((await KpisAsync()).ModuleStatus, Is.EqualTo("followUp"));

        await TaskAsync(AdhocTaskStatus.InProgress, urgent: true);
        Assert.That((await KpisAsync()).ModuleStatus, Is.EqualTo("requiresAction"));
    }

    [Test]
    public async Task Kpis_Leader_ScopedToOwnProperties()
    {
        await TaskAsync(AdhocTaskStatus.New);
        await TaskAsync(AdhocTaskStatus.New, propertyId: _otherProperty);
        await TaskAsync(AdhocTaskStatus.New, propertyId: _otherProperty);

        Assert.That((await KpisAsync(actor: Leader(_leader))).Open, Is.EqualTo(1));
        Assert.That((await KpisAsync(propertyId: _property, actor: Leader(_leader))).Open, Is.EqualTo(1));
        Assert.That((await KpisAsync()).Open, Is.EqualTo(3), "the owner sees every property");
    }

    [Test]
    public async Task Kpis_LeaderAskingOtherProperty_IsRefused()
    {
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            KpisAsync(propertyId: _otherProperty, actor: Leader(_leader)));
    }

    [Test]
    public async Task Kpis_Employee_IsRefused()
    {
        var employee = AdhocTestKit.NextSiteId();
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, _property, employee);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => KpisAsync(actor: Leader(employee)));
    }

    [Test]
    public async Task Kpis_FromAfterTo_IsRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => KpisAsync(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 1)));
    }

    [Test]
    public async Task Kpis_WindowOver53Weeks_IsRejected()
    {
        // 371 days (53 weeks) is the longest period; 372 is refused (the controller answers 400).
        Assert.That((await KpisAsync(new DateOnly(2025, 12, 4), new DateOnly(2026, 12, 10))).OnTimeRate, Is.Not.Empty);
        await Assert.ThrowsAsync<ArgumentException>(() => KpisAsync(new DateOnly(2025, 12, 3), new DateOnly(2026, 12, 10)));
    }
}
