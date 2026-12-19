#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using BcCompliance = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Compliance;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using ControlTaskLink = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.ControlTaskLink;
using SdkCase = Microting.eForm.Infrastructure.Data.Entities.Case;

/// <summary>
/// The tenant of every part 5 (shared calendar) fixture: <see cref="ComplianceRolloutTestBase"/> (module switched on)
/// with a fixed clock and the seeding of running controls and their rounds.
/// <para>The clock. <see cref="Now"/> is 10:00 UTC on Wednesday of week 4 of <see cref="FieldFrequencyTestBase"/>, so
/// <see cref="Today"/> (the Copenhagen date of <see cref="Now"/>) is "Wed w4" whatever day the test runs. It is the
/// <see cref="TimeProvider"/> of the fixture, and every calendar service the fixture resolves reads it as its
/// <c>UtcNow</c>. Weeks 5 and 6 (the week the test runs in and the next) get day names too ("Thu w5").</para>
/// <para>A fixture of part 5 lives in namespace <see cref="NewTableGuard.PartThreeNamespace"/>, so neither table
/// guard reports it.</para>
/// </summary>
public abstract class SharedCalendarTestBase : ComplianceRolloutTestBase
{
    private const int OpenStatus = 66;
    private const int CompletedStatus = 100;
    private const int RetractedStatus = 77;

    /// <summary>The fixture's clock, fixed at <see cref="Now"/>.</summary>
    protected FakeTimeProvider Clock = null!;

    /// <summary>What a seeded round is: open, done (Status 100) or retracted (case removed, Status 77).</summary>
    protected enum RoundKind { Open, Done, Retracted }

    /// <summary>A running control made by a rollout run and the planning's Start.</summary>
    protected sealed record RunningControl(int LinkId, int PropertyId, int AreaRulePlanningId, int ItemPlanningId,
        int TemplateId, int CheckListId);

    /// <summary>One seeded round: its compliance row and its SDK case.</summary>
    protected sealed record SeededRound(int ComplianceId, int SdkCaseId);

    /// <summary>10:00 UTC on Wednesday of week 4.</summary>
    protected DateTimeOffset Now => new(Day(4, DayOfWeek.Wednesday).AddHours(10), TimeSpan.Zero);

    /// <summary>The Copenhagen date of <see cref="Now"/>, at midnight (Kind Utc, as the services compare dates).</summary>
    protected DateTime Today =>
        DateTime.SpecifyKind(ComplianceFutureTaskGuard.TodayInCopenhagen(Now.UtcDateTime).Date, DateTimeKind.Utc);

    /// <summary>The start every running control's series is moved to: Wednesday of week 1.</summary>
    protected DateTime SeriesStart => Day(1, DayOfWeek.Wednesday);

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        Clock = new FakeTimeProvider(Now);
        services.AddSingleton<TimeProvider>(Clock);
        services.AddTransient<IBackendConfigurationCalendarService>(sp =>
        {
            var calendar = ActivatorUtilities.CreateInstance<BackendConfigurationCalendarService>(sp);
            calendar.UtcNow = () => Clock.GetUtcNow().UtcDateTime;
            return calendar;
        });
    }

    [SetUp]
    public void NameWeeksFiveAndSix()
    {
        for (var i = 28; i < 42; i++)
        {
            var day = Day(1, DayOfWeek.Monday).AddDays(i);
            Names.Day(day, $"{day.DayOfWeek.ToString()[..3]} w{i / 7 + 1}");
        }
    }

    /// <summary>
    /// A running weekly control of the template on the property: a set with the template (on the property, or on
    /// each stable when <paramref name="placeId"/> is given), a rollout run for the group, and the planning's Start
    /// of the control (of the place's control). Start refuses a past date, so the series is then moved to
    /// <see cref="SeriesStart"/> in the task and its planning: its rounds fall on Wednesdays from week 1.
    /// </summary>
    protected async Task<RunningControl> SeedRunningControlAsync(int propertyId, int templateId, int workerTagId,
        int? placeId = null)
    {
        var appliesTo = placeId == null ? ControlAppliesTo.Property : ControlAppliesTo.EachStable;
        var setId = await SetWithAsync($"Sæt {templateId}", (templateId, appliesTo));
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, workerTagId, propertyId));
        var run = await StartRunAsync(rolloutId);
        var ran = await RunPropertyAsync(rolloutId, run.RunId, propertyId);
        Assert.That(ran.Success, Is.True, ran.Message);

        var link = await LinkOfAsync(propertyId, templateId, placeId);
        var started = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(new ControlPlanningActionModel
        {
            Action = ControlPlanningAction.Start, LinkIds = [link.Id]
        }));
        Assert.That(started.Success, Is.True, started.Message);
        Assert.That(started.Model.Single().Success, Is.True, started.Model.Single().Message);

        await MoveSeriesStartAsync(link.AreaRulePlanningId, link.ItemPlanningId, SeriesStart);
        return new RunningControl(link.Id, propertyId, link.AreaRulePlanningId, link.ItemPlanningId, templateId,
            await CheckListOfAsync(templateId));
    }

    private async Task<ControlTaskLink> LinkOfAsync(int propertyId, int templateId, int? placeId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.ControlTemplateId == templateId && x.Part == ControlTaskPart.Main)
            .Where(x => placeId == null ? x.PropertyLocationId == null : x.PropertyLocationId == placeId)
            .SingleAsync();
        Assert.That(link.AreaRulePlanningId, Is.GreaterThan(0), "the run made the control's task");
        return link;
    }

    private async Task MoveSeriesStartAsync(int areaRulePlanningId, int itemPlanningId, DateTime start)
    {
        start = DateTime.SpecifyKind(start.Date, DateTimeKind.Utc);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var task = await db.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == areaRulePlanningId);
        Assert.That(task.StartDate?.DayOfWeek, Is.EqualTo(start.DayOfWeek), "the rollout starts on the series' weekday");
        await db.AreaRulePlannings.Where(x => x.Id == areaRulePlanningId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.StartDate, start));
        await using var ip = CreateFreshItemsPlanningDbContext();
        await ip.Plannings.Where(x => x.Id == itemPlanningId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.StartDate, start));
    }

    /// <summary>
    /// One deployed round of a planning, as the services leave it: an SDK case of the planning's form for the site
    /// (MicrotingUid null, so no cloud call), its PlanningCase and PlanningCaseSite, and the Compliance row.
    /// Open: case Status 66, row live. Done: case Status 100 with DoneAt (and DoneAtUserModifiable)
    /// <paramref name="doneAt"/> (default the deadline at 10:00), row removed, as a completion leaves it.
    /// Retracted: case removed with Status 77, row live.
    /// </summary>
    protected async Task<SeededRound> SeedRoundAsync(int itemPlanningId, int propertyId, DateTime deadline,
        RoundKind kind, DateTime? doneAt = null, int? siteId = null)
    {
        deadline = DateTime.SpecifyKind(deadline.Date, DateTimeKind.Utc);
        var site = siteId ?? SiteId;
        await using var ip = CreateFreshItemsPlanningDbContext();
        var formId = await ip.Plannings.Where(x => x.Id == itemPlanningId).Select(x => x.RelatedEFormId).SingleAsync();
        var status = kind switch
        {
            RoundKind.Done => CompletedStatus,
            RoundKind.Retracted => RetractedStatus,
            _ => OpenStatus
        };
        var done = kind == RoundKind.Done
            ? DateTime.SpecifyKind(doneAt ?? deadline.AddHours(10), DateTimeKind.Utc)
            : (DateTime?)null;

        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var sdkCase = new SdkCase
        {
            SiteId = site, CheckListId = formId, Status = status, MicrotingUid = null, DoneAt = done,
            DoneAtUserModifiable = done,
            WorkflowState = kind == RoundKind.Retracted ? Constants.WorkflowStates.Removed : Constants.WorkflowStates.Created
        };
        await sdk.Cases.AddAsync(sdkCase);
        await sdk.SaveChangesAsync();

        var planningCase = new PlanningCase
        {
            PlanningId = itemPlanningId, Status = status, MicrotingSdkeFormId = formId,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ip.PlanningCases.AddAsync(planningCase);
        await ip.SaveChangesAsync();
        await ip.PlanningCaseSites.AddAsync(new PlanningCaseSite
        {
            PlanningId = itemPlanningId, PlanningCaseId = planningCase.Id, MicrotingSdkSiteId = site,
            MicrotingSdkeFormId = formId, MicrotingSdkCaseId = sdkCase.Id, Status = status,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await ip.SaveChangesAsync();

        await using var db = CreateFreshBackendConfigurationDbContext();
        var compliance = new BcCompliance
        {
            PlanningId = itemPlanningId, PropertyId = propertyId, Deadline = deadline,
            StartDate = deadline.AddDays(-7), MicrotingSdkCaseId = sdkCase.Id, MicrotingSdkeFormId = formId,
            WorkflowState = kind == RoundKind.Done ? Constants.WorkflowStates.Removed : Constants.WorkflowStates.Created,
            CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await db.Compliances.AddAsync(compliance);
        await db.SaveChangesAsync();
        return new SeededRound(compliance.Id, sdkCase.Id);
    }

    /// <summary>Drags the round of a task on <paramref name="from"/> to <paramref name="to"/> ("only this one").</summary>
    protected async Task MoveRoundAsync(int areaRulePlanningId, DateTime from, DateTime to)
    {
        var moved = await RequestAsync((IBackendConfigurationCalendarService x) => x.MoveTask(
            new CalendarTaskMoveRequestModel
            {
                Id = areaRulePlanningId, OriginalDate = $"{Key(from)}T00:00:00Z", NewDate = $"{Key(to)}T00:00:00Z",
                NewStartHour = 9, Scope = "this"
            }));
        Assert.That(moved.Success, Is.True, moved.Message);
    }
}
