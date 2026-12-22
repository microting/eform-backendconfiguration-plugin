#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.TaskReminders;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldFrequencyUnit = Microting.eForm.Infrastructure.Constants.FieldFrequencyUnit;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Part 4b, the consequences of a round's rule hits (module on): a follow-up for each CreateFollowUp hit ("Til
/// fordeling" unless the rule's group has members on the property), a reminder for each SendReminder hit (only while
/// the reminder gate is on), each made once whatever the number of finishers, and the office's rules. The form is
/// <see cref="ControlFollowUpTestBase.RulesBaselineShapes"/> unless a test says otherwise: a Number "Temperatur" °C
/// 2..8 (outside → follow-up in 3 days, above → photo), a SingleSelect "Tilstand" ("Snavset" → comment), a weekly
/// CheckBox "Utæt" (checked → reminder in 2 days) and a Picture.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpConsequenceTests : ControlFollowUpTestBase
{
    private const int NumberField = 0;
    private const int CheckBoxField = 2;

    private const string PropertyName = "Regelgården";

    private static readonly string[] AllFire = ["9,5", "1", "1"];

    private static readonly TimeZoneInfo Copenhagen = PropertyTimeZones.Resolve(null);

    private readonly List<AsyncServiceScope> _scopes = [];

    [TearDown]
    public async Task DisposeScopes()
    {
        foreach (var scope in _scopes)
        {
            await scope.DisposeAsync();
        }

        _scopes.Clear();
    }

    // ------------------------------------------------------------------ helpers

    private sealed record Sut(ControlRuleRunner Runner, ControlRuleConsequences Consequences);

    /// <summary>
    /// The rule run with its consequences, as DI builds them, in a new request scope: the clock at
    /// <paramref name="now"/> (default the real one), the Adhoc service <paramref name="adhoc"/> (default the
    /// fixture's counting one) and the logger <paramref name="logger"/>.
    /// </summary>
    private async Task<Sut> SutAsync(DateTime? now = null, IBackendConfigurationAdhocService? adhoc = null,
        ILogger<ControlRuleConsequences>? logger = null)
    {
        var sp = await ScopeAsync();
        var db = sp.GetRequiredService<BackendConfigurationPnDbContext>();
        var core = sp.GetRequiredService<IEFormCoreService>();
        var consequences = new ControlRuleConsequences(db, core,
            adhoc ?? sp.GetRequiredService<IBackendConfigurationAdhocService>(),
            sp.GetRequiredService<IWorkerTagMembershipService>(),
            logger ?? sp.GetRequiredService<ILogger<ControlRuleConsequences>>());
        if (now is { } at)
        {
            consequences.UtcNow = () => at;
        }

        return new Sut(new ControlRuleRunner(db, core, sp.GetRequiredService<IControlFormFields>(),
            sp.GetRequiredService<ILogger<ControlRuleRunner>>(), consequences), consequences);
    }

    /// <summary>
    /// The real Adhoc service with the real group lookups. The fixture's own (<see cref="ComplianceStatusTestBase"/>)
    /// answers that no group has members, as the office registration's tests need.
    /// </summary>
    private async Task<IBackendConfigurationAdhocService> AdhocWithGroupsAsync()
    {
        var sp = await ScopeAsync();
        return AdhocTestKit.CreateSut(sp.GetRequiredService<BackendConfigurationPnDbContext>(),
            sp.GetRequiredService<IEFormCoreService>(), new FakeAdhocPhotoStorage(),
            sp.GetRequiredService<IWorkerTagMembershipService>());
    }

    /// <summary>A new request scope, disposed after the test.</summary>
    private async Task<IServiceProvider> ScopeAsync()
    {
        var scope = await RequestAsync((IServiceScopeFactory x) => Task.FromResult(x.CreateAsyncScope()));
        _scopes.Add(scope);
        return scope.ServiceProvider;
    }

    /// <summary>The reminder gate starts off in every test: the database is shared by the fixture's tests.</summary>
    [SetUp]
    public async Task RemindersOff()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.PluginConfigurationValues.Where(x => x.Name == ControlRemindersSwitch.SettingName)
            .ExecuteDeleteAsync();
    }

    /// <summary>
    /// A running control of <paramref name="shapes"/> (default the baseline's) and one of its rounds a week or more in
    /// the past, module on: a completion's done date is then the round's day (a future one is clamped to now), so
    /// the answer date is known.
    /// </summary>
    private async Task<(int PropertyId, DateTime Day, SeededRound Round)> ControlRoundAsync(
        params TemplateFieldSeed[] shapes)
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync(PropertyName);
        var (day, round) = await SeedControlRoundAsync(propertyId, "Hold Regel",
            shapes.Length == 0 ? RulesBaselineShapes : shapes);
        await SwitchOnAsync();
        return await PastRoundAsync(propertyId, day, round);
    }

    /// <summary>Another round of <paramref name="open"/>'s control, a whole number of weeks before it and in the past.</summary>
    private async Task<(int PropertyId, DateTime Day, SeededRound Round)> PastRoundAsync(int propertyId,
        DateTime day, SeededRound open)
    {
        var past = day;
        while (past >= DateTime.UtcNow.Date.AddDays(-7))
        {
            past = past.AddDays(-7);
        }

        var link = await TaskLinkOfAsync(open);
        var (complianceId, caseId) = await SeedRoundAsync(link.ItemPlanningId, propertyId, past);
        return (propertyId, past, open with { ComplianceId = complianceId, CaseId = caseId });
    }

    /// <summary>A Number "Temperatur" °C 2..8 whose follow-up rule has <paramref name="actionValue"/>, and a weekly text.</summary>
    private static TemplateFieldSeed[] FollowUpShapes(string actionValue) =>
    [
        new(FieldTypes.Number, "Temperatur", Unit: "°C", Min: "2", Max: "8",
            Rules:
            [
                new ComplianceFieldRuleModel
                {
                    Condition = FieldRuleCondition.OutsideLimits, Action = FieldRuleAction.CreateFollowUp,
                    ActionValue = actionValue
                }
            ]),
        // Shown every week, so the control is weekly, as SeedControlRoundAsync needs it.
        new(FieldTypes.Text, "Bemærkning", FrequencyUnit: FieldFrequencyUnit.Week, FrequencyEvery: 1)
    ];

    /// <summary>A new app's completion of the round with the answers in field order.</summary>
    private static CompleteEventRequest Completion(DateTime day, SeededRound round, string comment,
        params string[] values)
    {
        var request = new CompleteEventRequest
        {
            EventId = InvariantDigits(round.TaskId), Completed = true, CompletedBy = "Mads Medarbejder",
            ComplianceId = round.ComplianceId, MicrotingSdkCaseId = round.CaseId,
            ClientTsUnix = new DateTimeOffset(day.AddHours(10), TimeSpan.Zero).ToUnixTimeSeconds(),
            Comment = comment, DoneAtUserModifiable = DayKeyOf(day), RulesAware = true
        };
        request.FieldValues.AddRange(values.Select((value, i) => new FieldValueWrite
        {
            FieldId = round.FieldIds[i], Value = value
        }));
        return request;
    }

    private async Task<CompleteEventResponse> CompleteAsync(IControlRuleRunner runner, CompleteEventRequest request)
    {
        var response = await (await EventsSutAsync(SiteId, controlRuleRunner: runner)).CompleteEvent(request,
            new AdhocCallContext());
        Assert.That(response.Event.Completed, Is.True, "the completion is never refused");
        return response;
    }

    private async Task<List<ControlRuleHit>> HitsOfAsync(int caseId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlRuleHits.AsNoTracking().Where(x => x.MicrotingSdkCaseId == caseId)
            .OrderBy(x => x.FieldId).ThenBy(x => x.FieldRuleId).ToListAsync();
    }

    private async Task<ControlRuleHit> HitAsync(int caseId, FieldRuleAction action) =>
        (await HitsOfAsync(caseId)).Single(x => x.Action == action && x.FieldRuleId > 0);

    private async Task<List<AdhocTaskEntity>> FollowUpTasksAsync(int complianceId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AdhocTasks.AsNoTracking()
            .Where(x => x.SourceRef != null && x.SourceRef.StartsWith($"ctl:{complianceId}:"))
            .OrderBy(x => x.Id).ToListAsync();
    }

    private async Task<List<TaskNotification>> ControlRemindersAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.TaskNotifications.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.Kind == TaskNotificationKinds.ControlReminder)
            .OrderBy(x => x.Id).ToListAsync();
    }

    private async Task<ControlTaskLink> TaskLinkOfAsync(SeededRound round)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.AreaRulePlanningId == round.TaskId);
    }

    private async Task<string> ControlNameAsync(SeededRound round)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await ControlNaming.NameAsync(db, await TaskLinkOfAsync(round), DanishLanguageId, CancellationToken.None);
    }

    /// <summary>Turns the reminder gate on for the tenant, as the controller does once it runs the service release.</summary>
    private async Task RemindersOnAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.Database.ExecuteSqlRawAsync(
            @"INSERT INTO `PluginConfigurationValues`
                  (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`, `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
              VALUES ({0}, 'true', {1}, {1}, 1, {2}, 0, 0)",
            ControlRemindersSwitch.SettingName, DateTime.UtcNow, Constants.WorkflowStates.Created);
        Assert.That(await ControlRemindersSwitch.IsEnabledAsync(db), Is.True);
    }

    private static DateOnly DateOf(DateTime day) => DateOnly.FromDateTime(day);

    /// <summary>The answer date of a done round, as the consequences read it.</summary>
    private async Task<DateOnly> AnswerDateAsync(int caseId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var done = await sdk.Cases.Where(x => x.Id == caseId).Select(x => x.DoneAtUserModifiable ?? x.DoneAt)
            .SingleAsync();
        return DateOnly.FromDateTime(
            BackendConfiguration.Pn.Infrastructure.Helpers.ComplianceFutureTaskGuard.DateInCopenhagen(done!.Value));
    }

    /// <summary><paramref name="hour"/> o'clock on <paramref name="day"/> in Copenhagen, as UTC.</summary>
    private static DateTime At(DateOnly day, double hour) => TaskReminderTime.ToUtc(day, hour, Copenhagen);

    private async Task<(int, int, int)> FollowUpRowCountsAsync(int taskId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.AdhocTaskAssignments.CountAsync(x => x.AdhocTaskId == taskId),
            await db.AdhocTaskGroupAssignments.CountAsync(x => x.AdhocTaskId == taskId),
            await db.AdhocTaskPhotos.CountAsync(x => x.AdhocTaskId == taskId));
    }

    // ------------------------------------------------------------------ follow-ups

    [Test]
    public async Task ControlFollowUpRule_NoGroup_TilFordeling_DeadlinePlusDays_LinkedOnHit()
    {
        var (_, day, round) = await ControlRoundAsync();
        var sut = await SutAsync();

        await CompleteAsync(sut.Runner, Completion(day, round, "", AllFire));

        var hit = await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp);
        var task = (await FollowUpTasksAsync(round.ComplianceId)).Single();
        Assert.That(hit.AdhocTaskId, Is.EqualTo(task.Id), "the follow-up is linked on its hit");
        Assert.That(task.SourceRef,
            Is.EqualTo($"ctl:{round.ComplianceId}:{round.FieldIds[NumberField]}:{hit.FieldRuleId}"));
        Assert.That((task.Status, task.Urgent, task.CreatedByName, task.DeadlineDate),
            Is.EqualTo((AdhocTaskStatus.ToDistribute, false, ComplianceOfficeRegistrationService.FollowUpCreator,
                (DateOnly?)DateOf(day).AddDays(3))), "Til fordeling, due the answer date + 3 days");
        Assert.That(task.Title, Is.EqualTo(ControlFollowUpText.Title(await ControlNameAsync(round), "Temperatur")));
        Assert.That(task.Description, Is.EqualTo(
            $"Temperatur: 9,5 °C · {PropertyName} · runde {day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}"));
        Assert.That(await FollowUpRowCountsAsync(task.Id), Is.EqualTo((0, 0, 0)),
            "no assignee, no group and no photos copied");
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.SendReminder)).RemindOn, Is.Null,
            "the reminder gate is off");
    }

    [Test]
    public async Task ControlFollowUpRule_GroupAndUrgent_NewWithGroup()
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync(PropertyName);
        var group = await SeedWorkerTagAsync("Hold Opfølgning", propertyId, SiteId);
        var (open, openRound) = await SeedControlRoundAsync(propertyId, "Hold Regel",
            FollowUpShapes(string.Create(CultureInfo.InvariantCulture, $"3;g={group};u=1")));
        await SwitchOnAsync();
        var (_, day, round) = await PastRoundAsync(propertyId, open, openRound);

        var log = new RecordingLogger<ControlRuleConsequences>();

        await CompleteAsync((await SutAsync(adhoc: await AdhocWithGroupsAsync(), logger: log)).Runner,
            Completion(day, round, "", "9,5"));

        var task = (await FollowUpTasksAsync(round.ComplianceId)).Single();
        Assert.That(task.Status, Is.Not.EqualTo(AdhocTaskStatus.ToDistribute),
            "sent to the group; " + string.Join(" | ", log.Entries.Select(x => x.Message)));
        Assert.That(task.Urgent, Is.True);
        Assert.That(task.DeadlineDate, Is.EqualTo(DateOf(day).AddDays(3)));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.AdhocTaskGroupAssignments.Where(x => x.AdhocTaskId == task.Id)
            .Select(x => x.WorkerTagId).ToListAsync(), Is.EqualTo(new[] { group }));
        Assert.That(await db.AdhocTaskAssignments.CountAsync(x => x.AdhocTaskId == task.Id), Is.Zero,
            "a rule's follow-up is never assigned to a worker");
    }

    /// <summary>Review Focus 2: the rule's group has members, but none on this property.</summary>
    [Test]
    public async Task ControlFollowUpRule_GroupWithoutMembersOnProperty_TilFordeling()
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync(PropertyName);
        var other = await SeedPropertyAsync("Andengården");
        var elsewhere = await SeedSiteAsync("Ole Anden", other);
        var group = await SeedWorkerTagAsync("Hold Andengården", other, elsewhere);
        var (day, round) = await SeedControlRoundAsync(propertyId, "Hold Regel",
            FollowUpShapes(string.Create(CultureInfo.InvariantCulture, $"3;g={group};u=1")));
        await SwitchOnAsync();
        var log = new RecordingLogger<ControlRuleConsequences>();

        await CompleteAsync((await SutAsync(logger: log)).Runner, Completion(day, round, "", "9,5"));

        var task = (await FollowUpTasksAsync(round.ComplianceId)).Single();
        Assert.That((task.Status, task.Urgent), Is.EqualTo((AdhocTaskStatus.ToDistribute, true)));
        Assert.That(await FollowUpRowCountsAsync(task.Id), Is.EqualTo((0, 0, 0)), "no group, no assignee");
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.EqualTo(task.Id));
        Assert.That(log.Entries.Where(x => x.Level == LogLevel.Information && x.Message.Contains("Til fordeling")),
            Has.Exactly(1).Items);
        Assert.That(log.Entries.Where(x => x.Level >= LogLevel.Warning), Is.Empty);
    }

    /// <summary>
    /// Review Focus 6: two finishers of one round on two service instances. The first is held inside CreateFollowUp
    /// after it claimed the hit; the second (the replay of the same request) finds the hit claimed and asks for no
    /// follow-up, so the Adhoc service's own lock is never what stops a second task.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRule_TwoParallelCompletes_OneHitOneTask()
    {
        var (_, day, round) = await ControlRoundAsync();
        var request = Completion(day, round, "", AllFire);
        request.RequestId = Guid.NewGuid().ToString();

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var real = (await ScopeAsync()).GetRequiredService<IBackendConfigurationAdhocService>();
        var held = Substitute.For<IBackendConfigurationAdhocService>();
        held.CreateFollowUp(Arg.Any<AdhocFollowUpCreateModel>()).Returns(async call =>
        {
            entered.TrySetResult();
            await release.Task;
            return await real.CreateFollowUp(call.Arg<AdhocFollowUpCreateModel>());
        });

        var first = (await EventsSutAsync(SiteId, controlRuleRunner: (await SutAsync(adhoc: held)).Runner))
            .CompleteEvent(request, new AdhocCallContext());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var second = (await EventsSutAsync(SiteId, controlRuleRunner: (await SutAsync()).Runner))
            .CompleteEvent(request, new AdhocCallContext());
        await second.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.That(FollowUpCalls, Is.Zero, "the second finisher lost the claim and asked for nothing");
        release.SetResult();
        var responses = await Task.WhenAll(first, second);

        Assert.That(responses.Select(x => x.Replayed), Is.EquivalentTo(new[] { false, true }));
        Assert.That(FollowUpCalls, Is.EqualTo(1));
        var task = (await FollowUpTasksAsync(round.ComplianceId)).Single();
        var hits = await HitsOfAsync(round.CaseId);
        Assert.That(hits, Has.Count.EqualTo(4), "one hit per fired rule");
        Assert.That(hits.Single(x => x.Action == FieldRuleAction.CreateFollowUp).AdhocTaskId, Is.EqualTo(task.Id));
    }

    /// <summary>A hit claimed by a finisher that crashed: a fresh claim is left alone, a stale one is taken over.</summary>
    [Test]
    public async Task ControlFollowUpRule_StaleClaim_TakenOver()
    {
        var (_, day, round) = await ControlRoundAsync();
        await CompleteAsync(await RuleRunnerAsync(), Completion(day, round, "", AllFire));
        var hit = await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp);
        Assert.That((hit.Version, hit.AdhocTaskId), Is.EqualTo((1, (int?)null)), "arrange: hits only");

        async Task ClaimedAgoAsync(TimeSpan ago)
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            var at = DateTime.UtcNow - ago;
            await db.ControlRuleHits.Where(x => x.Id == hit.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Version, 2).SetProperty(x => x.UpdatedAt, at));
        }

        await ClaimedAgoAsync(TimeSpan.FromSeconds(30));
        await (await SutAsync()).Consequences.FinishAsync(round.CaseId);
        Assert.That(FollowUpCalls, Is.Zero, "a claim of 30 seconds ago is another finisher at work");
        Assert.That(await FollowUpTasksAsync(round.ComplianceId), Is.Empty);

        await ClaimedAgoAsync(TimeSpan.FromMinutes(3));
        await (await SutAsync()).Consequences.FinishAsync(round.CaseId);

        var task = (await FollowUpTasksAsync(round.ComplianceId)).Single();
        var after = await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp);
        Assert.That((after.AdhocTaskId, after.Version), Is.EqualTo(((int?)task.Id, 3)));
        Assert.That(FollowUpCalls, Is.EqualTo(1));
    }

    /// <summary>The completion Task 0 recorded from an old app (no field 11, no request id) still makes both.</summary>
    [Test]
    public async Task ControlFollowUpRule_OldAppCompletion_NoField11_FollowUpCreated()
    {
        var (propertyId, day, template, _) = await SeedRulesBaselineAsync();
        await SwitchOnAsync();
        await RemindersOnAsync();
        var request = RecordedOldAppCompletion(day, template);
        Assert.That(request.HasRulesAware || request.RequestId.Length > 0, Is.False, "arrange: an old app's request");

        await CompleteAsync((await SutAsync()).Runner, request);

        // The recorded round is ahead: its done date is clamped to now.
        var answered = await AnswerDateAsync(template.CaseId);
        var task = (await FollowUpTasksAsync(template.ComplianceId)).Single();
        Assert.That(task.DeadlineDate, Is.EqualTo(answered.AddDays(3)));
        Assert.That((await HitAsync(template.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId,
            Is.EqualTo(task.Id));
        var reminder = (await ControlRemindersAsync(propertyId)).Single();
        Assert.That((reminder.AreaRulePlanningId, reminder.PlanDayKey),
            Is.EqualTo((template.TaskId, answered.AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        Assert.That((await HitAsync(template.CaseId, FieldRuleAction.SendReminder)).RemindOn,
            Is.EqualTo(answered.AddDays(2).ToDateTime(TimeOnly.MinValue)));
    }

    /// <summary>The completion was written and its hits too, then the request crashed: its replay makes the follow-up once.</summary>
    [Test]
    public async Task ControlFollowUpRule_CrashAfterHit_ReplayFinishes()
    {
        var (_, day, round) = await ControlRoundAsync();
        var request = Completion(day, round, "", AllFire);
        request.RequestId = Guid.NewGuid().ToString();
        await CompleteAsync(await RuleRunnerAsync(), request);
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.Null,
            "arrange: the hit is stored, its follow-up is not");

        var replay = await CompleteAsync((await SutAsync()).Runner, request);
        var again = await CompleteAsync((await SutAsync()).Runner, request);

        Assert.That((replay.Replayed, again.Replayed), Is.EqualTo((true, true)));
        var task = (await FollowUpTasksAsync(round.ComplianceId)).Single();
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.EqualTo(task.Id));
        Assert.That(FollowUpCalls, Is.EqualTo(1), "the second replay finds the follow-up made");
    }

    /// <summary>A follow-up that fails never fails the completion; its hit waits, and the next finish makes it.</summary>
    [Test]
    public async Task ControlFollowUpRule_FollowUpFails_CompletionSucceeds_HitWaits()
    {
        var (_, day, round) = await ControlRoundAsync();
        var log = new RecordingLogger<ControlRuleConsequences>();
        FollowUpsFail = true;

        await CompleteAsync((await SutAsync(logger: log)).Runner, Completion(day, round, "Fundet utæt", AllFire));

        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.Null);
        Assert.That(await FollowUpTasksAsync(round.ComplianceId), Is.Empty);
        var errors = log.Entries.Where(x => x.Level >= LogLevel.Error).ToList();
        Assert.That(errors, Has.Count.EqualTo(1));
        Assert.That(errors[0].Message, Does.Contain($"case {InvariantDigits(round.CaseId)}"));
        foreach (var text in new[] { "9,5", "Temperatur", "Fundet utæt", PropertyName })
        {
            Assert.That(errors[0].Message, Does.Not.Contain(text), "identifiers only");
        }

        FollowUpsFail = false;
        await (await SutAsync()).Consequences.FinishAsync(round.CaseId);

        var task = (await FollowUpTasksAsync(round.ComplianceId)).Single();
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.EqualTo(task.Id),
            "the failed finisher released its claim, so the next finish made it at once");
    }

    /// <summary>Carry from Task 6: a hit stored without its version row (a crash between the two saves) is repaired.</summary>
    [Test]
    public async Task ControlFollowUpRule_HitWithoutVersionRow_Repaired()
    {
        var (_, day, round) = await ControlRoundAsync();
        await CompleteAsync(await RuleRunnerAsync(), Completion(day, round, "", AllFire));
        var hit = await HitAsync(round.CaseId, FieldRuleAction.RequirePhoto);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.ControlRuleHitVersions.Where(x => x.ControlRuleHitId == hit.Id).ExecuteDeleteAsync(),
                Is.EqualTo(1), "arrange: the hit's version row is lost");
        }

        await (await SutAsync()).Consequences.FinishAsync(round.CaseId);
        await (await SutAsync()).Consequences.FinishAsync(round.CaseId);

        await using var check = CreateFreshBackendConfigurationDbContext();
        var versions = await check.ControlRuleHitVersions.AsNoTracking().Where(x => x.ControlRuleHitId == hit.Id)
            .ToListAsync();
        Assert.That(versions, Has.Count.EqualTo(1), "repaired once");
        Assert.That((versions[0].Version, versions[0].FieldRuleId, versions[0].Action, versions[0].EvidenceMissing,
                versions[0].Text, versions[0].AdhocTaskId),
            Is.EqualTo((1, hit.FieldRuleId, hit.Action, hit.EvidenceMissing, hit.Text, (int?)null)));
        var hitIds = (await HitsOfAsync(round.CaseId)).Select(x => x.Id).OrderBy(x => x).ToList();
        Assert.That(await check.ControlRuleHitVersions.Where(x => hitIds.Contains(x.ControlRuleHitId))
                .Select(x => x.ControlRuleHitId).OrderBy(x => x).ToListAsync(), Is.EqualTo(hitIds),
            "every hit has exactly its insert's row");
    }

    // ------------------------------------------------------------------ reminders

    [Test]
    public async Task ControlFollowUpReminder_RowPlanned_Times_Texts_RemindOn()
    {
        var (propertyId, day, round) = await ControlRoundAsync();
        await RemindersOnAsync();
        var now = At(DateOf(day), 10);

        await CompleteAsync((await SutAsync(now: now)).Runner, Completion(day, round, "", AllFire));

        var remindDay = DateOf(day).AddDays(2);
        var (sendAt, lastAt) = ControlReminderTimes.For(remindDay, Copenhagen);
        var row = (await ControlRemindersAsync(propertyId)).Single();
        Assert.Multiple(() =>
        {
            Assert.That((row.SdkSiteId, row.AreaRulePlanningId, row.PlanDayKey, row.ComplianceId),
                Is.EqualTo((SiteId, round.TaskId, DayKeyOf(day.AddDays(2)), (int?)null)));
            Assert.That((row.SendAtUtc, row.PlannedStartUtc), Is.EqualTo((sendAt, lastAt)), "07:00 to 20:00 local");
            Assert.That(row.State, Is.EqualTo(TaskNotificationState.Pending));
            Assert.That(row.Body, Is.EqualTo($"Utæt · {PropertyName}"));
        });
        Assert.That(row.Title, Is.EqualTo("Påmindelse: " + await ControlNameAsync(round)));
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.SendReminder)).RemindOn,
            Is.EqualTo(day.Date.AddDays(2)));

        // A repeat plans nothing more.
        await (await SutAsync(now: now)).Consequences.FinishAsync(round.CaseId);
        Assert.That(await ControlRemindersAsync(propertyId), Has.Count.EqualTo(1));
    }

    /// <summary>Review Focus 3: a backdated completion whose reminder evening has passed.</summary>
    [Test]
    public async Task ControlFollowUpReminder_DayAlreadyPast_NotPlanned_RemindOnSet()
    {
        var (propertyId, day, round) = await ControlRoundAsync();
        await RemindersOnAsync();

        await CompleteAsync((await SutAsync(now: At(DateOf(day).AddDays(2), 21))).Runner,
            Completion(day, round, "", AllFire));

        Assert.That(await ControlRemindersAsync(propertyId), Is.Empty, "20:00 has passed: nothing to send");
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.SendReminder)).RemindOn,
            Is.EqualTo(day.Date.AddDays(2)));
    }

    /// <summary>The task reminder planner reconciles task_due only: a planned control reminder is never touched.</summary>
    [Test]
    public async Task ControlFollowUpReminder_PlannerNeverCancelsIt()
    {
        var (propertyId, day, round) = await ControlRoundAsync();
        await RemindersOnAsync();
        await new DeviceToken
        {
            AppId = "eform", InstallationId = Guid.NewGuid().ToString(), FcmToken = Guid.NewGuid().ToString("N"),
            SdkSiteId = SiteId, Platform = "android", TaskReminders = true
        }.Create(BackendConfigurationPnDbContext!);
        await CompleteAsync((await SutAsync(now: At(DateOf(day), 10))).Runner, Completion(day, round, "", AllFire));
        var before = (await ControlRemindersAsync(propertyId)).Single();

        var scopes = (await ScopeAsync()).GetRequiredService<IServiceScopeFactory>();
        var log = new RecordingLogger<TaskReminderPlanner>();
        foreach (var at in new[] { At(DateOf(day).AddDays(2), 6), At(DateOf(day).AddDays(2), 12) })
        {
            using var planner = new TaskReminderPlanner(scopes, new TaskReminderSignals(), new TaskReminderOptions(),
                new FakeTimeProvider(new DateTimeOffset(at, TimeSpan.Zero)), log);
            await planner.PlanPropertyAsync(propertyId, CancellationToken.None);
        }

        var after = (await ControlRemindersAsync(propertyId)).Single();
        Assert.That((after.Id, after.State, after.UpdatedAtUtc, after.Title, after.Body),
            Is.EqualTo((before.Id, TaskNotificationState.Pending, before.UpdatedAtUtc, before.Title, before.Body)));
    }

    /// <summary>I7: with the gate off a reminder hit waits; a finish after the gate is on plans it.</summary>
    [Test]
    public async Task ControlFollowUpReminder_GateOff_NotPlanned_HitPending_PlannedOnNextFinishAfterGateOn()
    {
        var (propertyId, day, round) = await ControlRoundAsync();
        var now = At(DateOf(day), 10);

        await CompleteAsync((await SutAsync(now: now)).Runner, Completion(day, round, "", AllFire));

        Assert.That(await ControlRemindersAsync(propertyId), Is.Empty);
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.SendReminder)).RemindOn, Is.Null, "pending");
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.Not.Null,
            "the gate holds reminders only");

        await RemindersOnAsync();
        await (await SutAsync(now: now.AddHours(1))).Consequences.FinishAsync(round.CaseId);

        Assert.That((await ControlRemindersAsync(propertyId)).Single().PlanDayKey, Is.EqualTo(DayKeyOf(day.AddDays(2))));
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.SendReminder)).RemindOn,
            Is.EqualTo(day.Date.AddDays(2)));
    }

    // ------------------------------------------------------------------ the office

    private sealed record OfficeRound(int PropertyId, SeededRound Round, int LinkId, int WorkerSiteId);

    /// <summary>
    /// A control of the baseline's shapes and one of its rounds two weeks or more in the past, so the office may
    /// register it; a second worker of the property is the one it is registered for. Reminder gate on.
    /// </summary>
    private async Task<OfficeRound> OfficeRoundAsync(params TemplateFieldSeed[] shapes)
    {
        var (propertyId, _, round) = await ControlRoundAsync(shapes);
        await RemindersOnAsync();
        var worker = await SeedSiteAsync("Ole Medarbejder", propertyId);
        var link = await TaskLinkOfAsync(round);
        await RequestAsync((IUserService user) =>
        {
            user.GetCurrentUserFullName().Returns(Task.FromResult("Ole Kontor"));
            return Task.FromResult(0);
        });
        return new OfficeRound(propertyId, round, link.Id, worker);
    }

    private Task<T> OfficeAsync<T>(Func<IComplianceOfficeRegistrationService, Task<T>> call,
        Action<ComplianceOfficeRegistrationService>? configure = null) =>
        RequestAsync((IComplianceOfficeRegistrationService x) =>
        {
            configure?.Invoke((ComplianceOfficeRegistrationService)x);
            return call(x);
        });

    /// <summary>The dialog's registration: every rule fires, a deviation on "Temperatur" and a note.</summary>
    private static OfficeRegistrationModel Registration(OfficeRound office) => new()
    {
        SiteId = office.WorkerSiteId,
        DoneDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc),
        Note = "Ringet til værkføreren",
        Answers =
        [
            new OfficeRegistrationAnswerModel
            {
                FieldId = office.Round.FieldIds[NumberField], Value = "9,5", Deviation = true,
                DeviationNote = "Måleren viser for meget"
            },
            new OfficeRegistrationAnswerModel { FieldId = office.Round.FieldIds[1], Value = "2" },
            new OfficeRegistrationAnswerModel { FieldId = office.Round.FieldIds[CheckBoxField], Value = "checked" }
        ]
    };

    private async Task<OfficeRegistrationResultModel> RegisterAsync(OfficeRound office, OfficeRegistrationModel model,
        Action<ComplianceOfficeRegistrationService>? configure = null)
    {
        var answer = await OfficeAsync(x => x.RegisterAsync(office.Round.ComplianceId, model, CancellationToken.None),
            configure);
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }

    [Test]
    public async Task ControlFollowUpOffice_RulesRunWithSourceOffice_NotAssigned_DeviationsUnchanged()
    {
        var office = await OfficeRoundAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);

        var result = await RegisterAsync(office, Registration(office));

        var hits = await HitsOfAsync(office.Round.CaseId);
        var deviation = hits.Single(x => x.FieldRuleId == 0);
        Assert.That(result.FollowUpTaskIds, Is.EqualTo(new[] { deviation.AdhocTaskId!.Value }),
            "the answer lists the office's own follow-up, as in 4a");
        Assert.That(result.Warnings, Is.Empty);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.AdhocTaskAssignments.Where(x => x.AdhocTaskId == deviation.AdhocTaskId)
                .Select(x => x.WorkerId).ToListAsync(), Is.EqualTo(new[] { office.WorkerSiteId }),
                "the office's deviation is assigned to the worker, as in 4a");
        }

        var rules = hits.Where(x => x.FieldRuleId > 0).ToList();
        Assert.That(rules.Select(x => x.Action), Is.EquivalentTo(new[]
        {
            FieldRuleAction.CreateFollowUp, FieldRuleAction.RequirePhoto, FieldRuleAction.RequireComment,
            FieldRuleAction.SendReminder
        }));
        Assert.That(rules.Select(x => x.Source), Is.All.EqualTo(ControlHitSource.Office));
        Assert.That(rules.Single(x => x.Action == FieldRuleAction.RequirePhoto).EvidenceMissing, Is.True,
            "the office uploads no photo");
        Assert.That(rules.Single(x => x.Action == FieldRuleAction.RequireComment).EvidenceMissing, Is.False,
            "the note is the comment");

        var ruleTask = (await FollowUpTasksAsync(office.Round.ComplianceId))
            .Single(x => x.Id == rules.Single(h => h.Action == FieldRuleAction.CreateFollowUp).AdhocTaskId);
        Assert.That(ruleTask.Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
        Assert.That(await FollowUpRowCountsAsync(ruleTask.Id), Is.EqualTo((0, 0, 0)), "not assigned");
        Assert.That(ruleTask.DeadlineDate, Is.EqualTo(today.AddDays(3)));

        var reminder = (await ControlRemindersAsync(office.PropertyId)).Single();
        Assert.That((reminder.SdkSiteId, reminder.PlanDayKey),
            Is.EqualTo((office.WorkerSiteId, today.AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
            "the reminder goes to the chosen worker");

        // The Status panel: the follow-up hits are the deviations, and "påmindelse" is the reminder's day.
        var rounds = await RequestAsync((IComplianceStatusService x) =>
            x.GetRoundsAsync(office.LinkId, DateTime.UtcNow.Date.AddDays(-60), DateTime.UtcNow.Date.AddDays(60),
                CancellationToken.None));
        Assert.That(rounds.Success, Is.True, rounds.Message);
        var round = rounds.Model.Rounds.Single(x => x.ComplianceId == office.Round.ComplianceId);
        Assert.That(round.Deviations.Select(x => x.AdhocTaskId),
            Is.EquivalentTo(new[] { deviation.AdhocTaskId, ruleTask.Id }));
        Assert.That(round.RemindOn, Is.EqualTo(DateTime.UtcNow.Date.AddDays(2)));
    }

    /// <summary>
    /// I6: the repeat POST of a registered round (4a's "Opret opfølgninger igen") also finishes the rule consequences
    /// a failure left; its answer lists the office's follow-ups only, as 4a's.
    /// </summary>
    [Test]
    public async Task ControlFollowUpOffice_RepeatPost_FinishesPendingRuleConsequences()
    {
        var office = await OfficeRoundAsync();
        FollowUpsFail = true;
        var first = await RegisterAsync(office, Registration(office));
        Assert.That(first.FollowUpTaskIds, Is.Empty);
        Assert.That((await HitAsync(office.Round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.Null,
            "arrange: the rule's follow-up failed too");

        FollowUpsFail = false;
        var retryBody = new OfficeRegistrationModel
        {
            SiteId = 0, DoneDate = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), Answers = []
        };
        var retried = await RegisterAsync(office, retryBody);
        var again = await RegisterAsync(office, retryBody);

        var hits = await HitsOfAsync(office.Round.CaseId);
        var deviation = hits.Single(x => x.FieldRuleId == 0);
        Assert.That((retried.AlreadyRegistered, retried.CaseId), Is.EqualTo((true, office.Round.CaseId)));
        Assert.That(retried.FollowUpTaskIds, Is.EqualTo(new[] { deviation.AdhocTaskId!.Value }));
        Assert.That(retried.Warnings, Is.Empty);
        Assert.That((again.FollowUpTaskIds, again.Warnings), Is.EqualTo((retried.FollowUpTaskIds, retried.Warnings)),
            "the answer is 4a's, unchanged by the rule consequences");
        var ruleHit = hits.Single(x => x.Action == FieldRuleAction.CreateFollowUp && x.FieldRuleId > 0);
        Assert.That(ruleHit.AdhocTaskId, Is.Not.Null, "the repeat made the rule's follow-up");
        Assert.That(await FollowUpTasksAsync(office.Round.ComplianceId), Has.Count.EqualTo(2));
    }

    /// <summary>
    /// Fix round 1, carry (a): the office's reply raced the worker's completion in the app, and both completed the
    /// round. The app's rule hits make the follow-ups, so the office makes none of its own; there is one follow-up,
    /// the rule's, and the retry button owes nothing.
    /// </summary>
    [Test]
    public async Task ControlFollowUpOffice_AppCompletedTheRoundToo_OfficeMakesNoFollowUp_NoDouble()
    {
        var office = await OfficeRoundAsync();
        var appRule = await SutAsync();

        // The app's completion lands between the office's reply and its follow-ups: its rule run on the case.
        var result = await RegisterAsync(office, Registration(office), service => service.AfterRecord = () =>
            appRule.Runner.RunAsync(new ControlRuleRun(office.Round.CaseId, office.Round.ComplianceId,
                ControlHitSource.App), CancellationToken.None));

        var hits = await HitsOfAsync(office.Round.CaseId);
        var appFollowUp = hits.Single(x => x.Action == FieldRuleAction.CreateFollowUp && x.FieldRuleId > 0);
        Assert.That(appFollowUp.Source, Is.EqualTo(ControlHitSource.App));
        Assert.That(hits.Single(x => x.FieldRuleId == 0).AdhocTaskId, Is.Null, "the office made no follow-up");
        Assert.That((await FollowUpTasksAsync(office.Round.ComplianceId)).Select(x => x.Id),
            Is.EqualTo(new[] { appFollowUp.AdhocTaskId!.Value }), "one follow-up, the app's rule's");
        Assert.That(result.FollowUpTaskIds, Is.Empty);
        Assert.That(result.Warnings, Is.Empty);

        var retried = await RegisterAsync(office, RetryBody());
        Assert.That(retried.FollowUpTaskIds, Is.Empty);
        Assert.That(retried.Warnings, Is.Empty);
        Assert.That(await FollowUpTasksAsync(office.Round.ComplianceId), Has.Count.EqualTo(1), "the retry made none");
        Assert.That((await StatusRoundAsync(office)).FollowUpsPending, Is.False, "nothing is owed");

        // Fix round 2 (F2): only the office's own deviation is not owed; an office rule's follow-up still is.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var checkBoxRule = hits.Single(x => x.Action == FieldRuleAction.SendReminder);
            db.ControlRuleHits.Add(new ControlRuleHit
            {
                ControlTaskLinkId = appFollowUp.ControlTaskLinkId, PropertyId = appFollowUp.PropertyId,
                ComplianceId = appFollowUp.ComplianceId, MicrotingSdkCaseId = appFollowUp.MicrotingSdkCaseId,
                // Another field than the reminder's hit, so the (case, field, rule) key stays unique.
                FieldId = office.Round.FieldIds[3], FieldRuleId = checkBoxRule.FieldRuleId,
                Action = FieldRuleAction.CreateFollowUp, Source = ControlHitSource.Office, Version = 1,
                WorkflowState = Constants.WorkflowStates.Created, CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        Assert.That((await StatusRoundAsync(office)).FollowUpsPending, Is.True, "an office rule's follow-up is owed");
    }

    /// <summary>
    /// Fix round 2 (F1): the app completed the round too, but its rules only asked for a comment and sent a reminder,
    /// so no rule made a follow-up: the office makes its own.
    /// </summary>
    [Test]
    public async Task ControlFollowUpOffice_AppRoundWithoutFollowUpRule_OfficeMakesItsOwn()
    {
        var office = await OfficeRoundAsync();
        var appRule = await SutAsync();
        var model = Registration(office);
        model.Answers[NumberField].Value = "5";

        var result = await RegisterAsync(office, model, service => service.AfterRecord = () =>
            appRule.Runner.RunAsync(new ControlRuleRun(office.Round.CaseId, office.Round.ComplianceId,
                ControlHitSource.App), CancellationToken.None));

        var hits = await HitsOfAsync(office.Round.CaseId);
        Assert.That(hits.Where(x => x.FieldRuleId > 0).Select(x => (x.Source, x.Action)), Is.EquivalentTo(new[]
        {
            (ControlHitSource.App, FieldRuleAction.RequireComment), (ControlHitSource.App, FieldRuleAction.SendReminder)
        }), "arrange: the app's rules made no follow-up");
        var deviation = hits.Single(x => x.FieldRuleId == 0);
        Assert.That(deviation.AdhocTaskId, Is.Not.Null, "the office made its own follow-up");
        Assert.That(result.FollowUpTaskIds, Is.EqualTo(new[] { deviation.AdhocTaskId!.Value }));
        Assert.That(result.Warnings, Is.Empty);
        Assert.That((await StatusRoundAsync(office)).FollowUpsPending, Is.False);
    }

    /// <summary>
    /// Fix round 1: a 4a round (a form without rules) runs the office path as before: the deviation's follow-up,
    /// assigned to the worker, is the answer's only task, without warnings, and no rule hit is written.
    /// </summary>
    [Test]
    public async Task ControlFollowUpOffice_RoundWithoutRules_As4a()
    {
        var office = await OfficeRoundAsync(
            new TemplateFieldSeed(FieldTypes.Number, "Temperatur", Unit: "°C", Min: "2", Max: "8"),
            new TemplateFieldSeed(FieldTypes.Text, "Bemærkning", FrequencyUnit: FieldFrequencyUnit.Week,
                FrequencyEvery: 1));
        var model = new OfficeRegistrationModel
        {
            SiteId = office.WorkerSiteId,
            DoneDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc),
            Note = "Ringet til værkføreren",
            Answers =
            [
                new OfficeRegistrationAnswerModel
                {
                    FieldId = office.Round.FieldIds[NumberField], Value = "9,5", Deviation = true,
                    DeviationNote = "Måleren viser for meget"
                }
            ]
        };

        var result = await RegisterAsync(office, model);

        var hit = (await HitsOfAsync(office.Round.CaseId)).Single();
        Assert.That((hit.FieldRuleId, hit.Source, hit.Action),
            Is.EqualTo((0, ControlHitSource.Office, FieldRuleAction.CreateFollowUp)));
        Assert.That(result.FollowUpTaskIds, Is.EqualTo(new[] { hit.AdhocTaskId!.Value }));
        Assert.That(result.Warnings, Is.Empty);
        Assert.That(result.AlreadyRegistered, Is.False);
        Assert.That(await FollowUpTasksAsync(office.Round.ComplianceId), Has.Count.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.AdhocTaskAssignments.Where(x => x.AdhocTaskId == hit.AdhocTaskId)
            .Select(x => x.WorkerId).ToListAsync(), Is.EqualTo(new[] { office.WorkerSiteId }));
        Assert.That(await ControlRemindersAsync(office.PropertyId), Is.Empty);
    }

    /// <summary>
    /// Fix round 1, ruling 3: an office rule's follow-up still owed after the run adds 4a's "follow-up failed" warning
    /// to the first POST and to every repeat until it is made, as the Status tab's retry button shows it.
    /// </summary>
    [Test]
    public async Task ControlFollowUpOffice_RuleFollowUpOwed_ReplyWarns_AsTheRetryButton()
    {
        var office = await OfficeRoundAsync();
        var model = Registration(office);
        model.Answers[NumberField].Deviation = false;
        model.Answers[NumberField].DeviationNote = null;
        var warning = await RequestAsync((IBackendConfigurationLocalizationService x) =>
            Task.FromResult(x.GetString(ComplianceOfficeRegistrationErrors.FollowUpFailed)));
        FollowUpsFail = true;

        var first = await RegisterAsync(office, model);
        Assert.That(first.Warnings, Is.EqualTo(new[] { warning }), "the rule's follow-up failed");
        Assert.That((await StatusRoundAsync(office)).FollowUpsPending, Is.True);

        var stillFailing = await RegisterAsync(office, RetryBody());
        Assert.That(stillFailing.Warnings, Is.EqualTo(new[] { warning }));

        FollowUpsFail = false;
        var retried = await RegisterAsync(office, RetryBody());
        Assert.That(retried.Warnings, Is.Empty);
        Assert.That((await StatusRoundAsync(office)).FollowUpsPending, Is.False);
        Assert.That((await HitAsync(office.Round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.Not.Null);
    }

    /// <summary>
    /// Fix round 1, carry (b): the group had members when it was checked but the Adhoc service refuses it (it lost
    /// them since): the rule's follow-up goes to "Til fordeling" instead of failing on every finish.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRule_GroupRefusedByAdhoc_TilFordeling()
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync(PropertyName);
        var group = await SeedWorkerTagAsync("Hold Opfølgning", propertyId, SiteId);
        var (open, openRound) = await SeedControlRoundAsync(propertyId, "Hold Regel",
            FollowUpShapes(string.Create(CultureInfo.InvariantCulture, $"3;g={group};u=1")));
        await SwitchOnAsync();
        var (_, day, round) = await PastRoundAsync(propertyId, open, openRound);
        var log = new RecordingLogger<ControlRuleConsequences>();

        // The real group lookups find the member; the fixture's Adhoc service knows none, so it refuses the group.
        await CompleteAsync((await SutAsync(logger: log)).Runner, Completion(day, round, "", "9,5"));

        var task = (await FollowUpTasksAsync(round.ComplianceId)).Single();
        Assert.That((task.Status, task.Urgent), Is.EqualTo((AdhocTaskStatus.ToDistribute, true)));
        Assert.That(await FollowUpRowCountsAsync(task.Id), Is.EqualTo((0, 0, 0)));
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.EqualTo(task.Id));
        Assert.That(log.Entries.Where(x => x.Level == LogLevel.Information && x.Message.Contains("was refused")),
            Has.Exactly(1).Items);
        Assert.That(log.Entries.Where(x => x.Level >= LogLevel.Error), Is.Empty);
    }

    /// <summary>
    /// Fix round 1, carry (b): a rule's follow-up that was made and deleted since (the hit lost its link) is linked
    /// again, not made again.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRule_DeletedFollowUp_LinkedNotMadeAgain()
    {
        var (_, day, round) = await ControlRoundAsync();
        await CompleteAsync((await SutAsync()).Runner, Completion(day, round, "", AllFire));
        var hit = await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp);
        var taskId = hit.AdhocTaskId!.Value;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AdhocTasks.Where(x => x.Id == taskId)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.WorkflowState, Constants.WorkflowStates.Removed));
            await db.ControlRuleHits.Where(x => x.Id == hit.Id).ExecuteUpdateAsync(x => x
                .SetProperty(h => h.AdhocTaskId, (int?)null)
                .SetProperty(h => h.UpdatedAt, DateTime.UtcNow.AddHours(-1)));
        }

        var calls = FollowUpCalls;
        await (await SutAsync()).Consequences.FinishAsync(round.CaseId);

        Assert.That(FollowUpCalls, Is.EqualTo(calls + 1), "the follow-up was asked for");
        Assert.That((await HitAsync(round.CaseId, FieldRuleAction.CreateFollowUp)).AdhocTaskId, Is.EqualTo(taskId));
        Assert.That((await FollowUpTasksAsync(round.ComplianceId)).Select(x => x.Id), Is.EqualTo(new[] { taskId }),
            "not made again");
    }

    /// <summary>The repeat POST's body (4a's "Opret opfølgninger igen" sends no answers).</summary>
    private static OfficeRegistrationModel RetryBody() => new()
    {
        SiteId = 0, DoneDate = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), Answers = []
    };

    /// <summary>The office round's row on the Status tab.</summary>
    private async Task<ControlRoundModel> StatusRoundAsync(OfficeRound office)
    {
        var rounds = await RequestAsync((IComplianceStatusService x) =>
            x.GetRoundsAsync(office.LinkId, DateTime.UtcNow.Date.AddDays(-60), DateTime.UtcNow.Date.AddDays(60),
                CancellationToken.None));
        Assert.That(rounds.Success, Is.True, rounds.Message);
        return rounds.Model.Rounds.Single(x => x.ComplianceId == office.Round.ComplianceId);
    }
}
