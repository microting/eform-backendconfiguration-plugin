#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.CalendarAssignmentReconciliation;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere": the coverage pre-check and takeover (R10). Every source of duties makes a gap
/// for the last member; the takeover moves first and only then runs R9's unchanged save, so a failure after the move
/// leaves extra coverage, never missing coverage. The old page's resign is unchanged. The name starts with a part 2
/// switch-on prefix because the service reads the rollout and control tables (NewTableGuard), and the namespace is
/// part 8's because it reads and writes WorkerGroupSettings (PartEightTableGuard): neither guard is edited.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleSwitchOnWorkerTakeoverTests : LederWorkerTestBase
{
    private static readonly DateOnly ResignedAt = new(2026, 12, 20);
    private ICalendarAssignmentReconciliationService _reconciliation = null!;

    public enum Source
    {
        Control,
        Rollout,
        Calendar,
        Adhoc
    }

    /// <summary>Miljøteam is one per tenant database: each test starts without it.</summary>
    [SetUp]
    public async Task ForgetMiljoeteam()
    {
        _reconciliation = Substitute.For<ICalendarAssignmentReconciliationService>();
        await BackendConfigurationPnDbContext!.WorkerGroupSettings.Where(x => x.Kind == WorkerGroupKind.Miljoeteam)
            .ExecuteDeleteAsync();
    }

    private ComplianceWorkersService WorkerSaves()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        return new ComplianceWorkersService(AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), localization);
    }

    private ComplianceWorkerCoverageService Sut(Func<Task>? afterMove = null)
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        return new ComplianceWorkerCoverageService(WorkerSaves(), AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core),
            new WorkerTagMembershipService(LederTestData.CoreHelper(Core), BackendConfigurationPnDbContext!),
            _reconciliation, localization, TestContextLogger<ComplianceWorkerCoverageService>.Instance)
        {
            AfterMove = afterMove
        };
    }

    private sealed record Scene(int PropertyId, int TagId, Worker Leaving);

    /// <summary>A property, a group, and its only member with access there.</summary>
    private async Task<Scene> SceneAsync()
    {
        var property = await PropertyAsync();
        var tagId = await SdkTagAsync("Foder");
        var leaving = await CreateWorkerAsync(tags: [tagId]);
        await LinkAsync(property.Id, leaving.SiteId);
        return new Scene(property.Id, tagId, leaving);
    }

    private async Task<int> RolloutAsync(int defaultWorkerTagId)
    {
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = ActorId, UpdatedByUserId = ActorId };
        await set.Create(BackendConfigurationPnDbContext!);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date,
            DefaultWorkerTagId = defaultWorkerTagId, StartHour = 9, Duration = 1,
            CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await rollout.Create(BackendConfigurationPnDbContext!);
        return rollout.Id;
    }

    private async Task<int> ActivePlanningAsync(int propertyId)
    {
        var area = new Area
        {
            Type = AreaTypesEnum.Type1, ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await area.Create(BackendConfigurationPnDbContext!);
        var areaRule = new AreaRule
        {
            AreaId = area.Id, PropertyId = propertyId, EformId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await areaRule.Create(BackendConfigurationPnDbContext!);
        var arp = new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id, PropertyId = propertyId, AreaId = area.Id, ItemPlanningId = 0,
            StartDate = DateTime.UtcNow.Date, Status = true, RepeatType = 2, RepeatEvery = 1,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await arp.Create(BackendConfigurationPnDbContext!);
        return arp.Id;
    }

    /// <summary>One duty of <paramref name="source"/> for the group on the property.</summary>
    private async Task DutyAsync(Source source, int propertyId, int tagId)
    {
        var db = BackendConfigurationPnDbContext!;
        switch (source)
        {
            case Source.Control:
                await new ControlTaskLink
                {
                    ControlRolloutId = await RolloutAsync(0), PropertyId = propertyId, ControlTemplateId = 1,
                    LocationKey = 0, Part = ControlTaskPart.Main, Generation = 1, State = ControlState.Running,
                    AreaRulePlanningId = 1, WrittenName = "Kontrol", WrittenWorkerTagId = tagId,
                    CreatedByUserId = ActorId, UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case Source.Rollout:
                await new ControlRolloutProperty
                {
                    ControlRolloutId = await RolloutAsync(tagId), PropertyId = propertyId,
                    CreatedByUserId = ActorId, UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case Source.Calendar:
                await new AreaRulePlanningWorkerTag
                {
                    AreaRulePlanningId = await ActivePlanningAsync(propertyId), TagId = tagId,
                    WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = ActorId,
                    UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case Source.Adhoc:
                var task = new AdhocTaskEntity { Title = "Foder", Description = "", PropertyId = propertyId };
                AdhocTransitions.ApplyStatus(task, AdhocTaskStatus.InProgress);
                await task.Create(db);
                await new AdhocTaskGroupAssignment
                {
                    AdhocTaskId = task.Id, WorkerTagId = tagId, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
                }.Create(db);
                break;
        }
    }

    private async Task<int> MiljoeteamAsync()
    {
        var tagId = await SdkTagAsync("Miljøteam");
        await new WorkerGroupSetting
        {
            TagId = tagId, Kind = WorkerGroupKind.Miljoeteam, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(BackendConfigurationPnDbContext!);
        return tagId;
    }

    private static WorkerResignModel Resign(params WorkerTakeoverModel[] takeovers) =>
        new() { ResignedAt = ResignedAt, Takeovers = [.. takeovers] };

    private static WorkerTakeoverModel Takeover(Scene scene, int successorSiteId, int? tagId = null) =>
        new() { PropertyId = scene.PropertyId, TagId = tagId ?? scene.TagId, SuccessorSiteId = successorSiteId };

    private Task<bool> IsResignedAsync(Worker w) =>
        MicrotingDbContext!.Sites.AsNoTracking().Where(x => x.Id == w.SiteId)
            .SelectMany(x => x.SiteWorkers.Select(y => y.Worker.Resigned)).AnyAsync(x => x);

    private Task<bool> HasAccessAsync(Worker w, int propertyId) =>
        BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking().AnyAsync(x =>
            x.WorkerId == w.SiteId && x.PropertyId == propertyId && x.WorkflowState != Constants.WorkflowStates.Removed);

    private static async Task<string> RefusalAsync(Func<Task> action)
    {
        var e = await Assert.ThrowsAsync<ComplianceRequestException>(async () => await action());
        return string.Join(",", e!.ErrorKeys);
    }

    [TestCase(Source.Control)]
    [TestCase(Source.Rollout)]
    [TestCase(Source.Calendar)]
    [TestCase(Source.Adhoc)]
    public async Task Check_EverySource_MakesARequiredGapForTheLastMember(Source source)
    {
        var scene = await SceneAsync();
        await DutyAsync(source, scene.PropertyId, scene.TagId);

        var result = await Sut().CheckAsync(new WorkerCoverageCheckModel { SiteId = scene.Leaving.SiteId, Resign = true });

        Assert.That(result.Success, Is.True, result.Message);
        var gap = result.Model.Gaps.Single();
        Assert.Multiple(() =>
        {
            Assert.That(gap.PropertyId, Is.EqualTo(scene.PropertyId));
            Assert.That(gap.TagId, Is.EqualTo(scene.TagId));
            Assert.That(gap.Kind, Is.EqualTo(WorkerCoverageGapKinds.Required));
            Assert.That(gap.OpenCount + gap.Rollouts, Is.EqualTo(1));
            Assert.That(gap.Rollouts, Is.EqualTo(source == Source.Rollout ? 1 : 0));
            Assert.That(result.Model.Candidates.Select(x => x.SiteId), Does.Not.Contain(scene.Leaving.SiteId));
        });
    }

    [TestCase(Source.Control)]
    [TestCase(Source.Adhoc)]
    public async Task Check_ASecondMemberWithAccess_NoGap(Source source)
    {
        var scene = await SceneAsync();
        await DutyAsync(source, scene.PropertyId, scene.TagId);
        var other = await CreateWorkerAsync(tags: [scene.TagId]);
        await LinkAsync(scene.PropertyId, other.SiteId);

        var result = await Sut().CheckAsync(new WorkerCoverageCheckModel { SiteId = scene.Leaving.SiteId, Resign = true });

        Assert.That(result.Model.Gaps, Is.Empty);
    }

    [Test]
    public async Task Check_AClosedControl_IsNoDuty()
    {
        var scene = await SceneAsync();
        await new ControlTaskLink
        {
            ControlRolloutId = await RolloutAsync(0), PropertyId = scene.PropertyId, ControlTemplateId = 1,
            LocationKey = 0, Part = ControlTaskPart.Main, Generation = 1, State = ControlState.Closed,
            AreaRulePlanningId = 1, WrittenName = "Kontrol", WrittenWorkerTagId = scene.TagId,
            CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(BackendConfigurationPnDbContext!);

        var result = await Sut().CheckAsync(new WorkerCoverageCheckModel { SiteId = scene.Leaving.SiteId, Resign = true });

        Assert.That(result.Model.Gaps, Is.Empty);
    }

    [Test]
    public async Task Resign_WithoutTakeover_AnswersTheCoverageWithNoMessage_AndWritesNothing()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);

        var result = await Sut().ResignAsync(scene.Leaving.SiteId, Resign());

        Assert.Multiple(async () =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Is.Empty, "no toast: the dialog shows the takeover step");
            Assert.That(result.Model!.Coverage!.Gaps, Has.Count.EqualTo(1));
            Assert.That(await IsResignedAsync(scene.Leaving), Is.False);
            Assert.That(await StoredTagIdsAsync(scene.Leaving), Does.Contain(scene.TagId));
        });
    }

    [Test]
    public async Task Resign_WithATakeover_MovesFirst_ThenResigns()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);
        var successor = await CreateWorkerAsync();

        var result = await Sut().ResignAsync(scene.Leaving.SiteId, Resign(Takeover(scene, successor.SiteId)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.Multiple(async () =>
        {
            Assert.That(await HasAccessAsync(successor, scene.PropertyId), Is.True, "access first");
            Assert.That(await StoredTagIdsAsync(successor), Does.Contain(scene.TagId), "then the group");
            Assert.That(await IsResignedAsync(scene.Leaving), Is.True);
        });
        await _reconciliation.Received().ReconcileEventsForWorkerTagsAsync(
            Arg.Is<IReadOnlyCollection<int>>(x => x.Contains(scene.TagId)), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Resign_ASuccessorAlreadyInTheGroup_GetsOnlyTheAccess_AndTheGroupIsReconciled()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Calendar, scene.PropertyId, scene.TagId);
        var successor = await CreateWorkerAsync(tags: [scene.TagId]);

        var result = await Sut().ResignAsync(scene.Leaving.SiteId, Resign(Takeover(scene, successor.SiteId)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await HasAccessAsync(successor, scene.PropertyId), Is.True);
        await _reconciliation.Received().ReconcileEventsForWorkerTagsAsync(
            Arg.Is<IReadOnlyCollection<int>>(x => x.Contains(scene.TagId)), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Resign_AFailureAfterTheMove_LeavesTheWorkerUnresigned_AndTheSuccessorAssigned()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);
        var successor = await CreateWorkerAsync();

        // A direct assignment written between the move and the shared save: the shared resign refuses.
        var result = await Sut(() => ActiveEventNamingAsync(scene.PropertyId, scene.Leaving.SiteId))
            .ResignAsync(scene.Leaving.SiteId, Resign(Takeover(scene, successor.SiteId)));

        Assert.Multiple(async () =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Is.EqualTo("WorkerStillAssignedToEventsCannotResign"));
            Assert.That(await IsResignedAsync(scene.Leaving), Is.False);
            Assert.That(await StoredTagIdsAsync(successor), Does.Contain(scene.TagId), "extra coverage stays");
            Assert.That(await HasAccessAsync(successor, scene.PropertyId), Is.True);
        });
    }

    [Test]
    public async Task Resign_ADirectAssignment_IsRefusedWithTheSharedKey_BeforeAnyMove()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);
        await ActiveEventNamingAsync(scene.PropertyId, scene.Leaving.SiteId);
        var successor = await CreateWorkerAsync();

        var result = await Sut().ResignAsync(scene.Leaving.SiteId, Resign(Takeover(scene, successor.SiteId)));

        Assert.Multiple(async () =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Is.EqualTo("WorkerStillAssignedToEventsCannotResign"));
            Assert.That(await StoredTagIdsAsync(successor), Is.Empty, "nothing moved");
            Assert.That(await HasAccessAsync(successor, scene.PropertyId), Is.False);
        });
    }

    [Test]
    public async Task Resign_TheLeavingWorkerAsSuccessor_IsInvalid()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);

        var refusal = await RefusalAsync(() =>
            Sut().ResignAsync(scene.Leaving.SiteId, Resign(Takeover(scene, scene.Leaving.SiteId))));

        Assert.That(refusal, Is.EqualTo(ComplianceWorkerErrors.TakeoverInvalid));
        Assert.That(await IsResignedAsync(scene.Leaving), Is.False);
    }

    [Test]
    public async Task Resign_AStaleTakeover_IsIgnored()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);
        var other = await CreateWorkerAsync(tags: [scene.TagId]);
        await LinkAsync(scene.PropertyId, other.SiteId);

        // Someone covered the pair meanwhile; the takeover names a successor who does not exist.
        var result = await Sut().ResignAsync(scene.Leaving.SiteId, Resign(Takeover(scene, int.MaxValue)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await IsResignedAsync(scene.Leaving), Is.True);
    }

    [Test]
    public async Task Resign_TheLastMiljoeteamMember_MayGoWithoutASuccessor()
    {
        var property = await PropertyAsync();
        var miljoeteam = await MiljoeteamAsync();
        var leaving = await CreateWorkerAsync(tags: [miljoeteam]);
        await LinkAsync(property.Id, leaving.SiteId);

        var asked = await Sut().ResignAsync(leaving.SiteId, Resign());
        Assert.That(asked.Success, Is.False);
        Assert.That(asked.Model!.Coverage!.Gaps.Single().Kind, Is.EqualTo(WorkerCoverageGapKinds.Miljoeteam));

        var skipped = await Sut().ResignAsync(leaving.SiteId,
            new WorkerResignModel { ResignedAt = ResignedAt, SkipMiljoeteam = true });

        Assert.That(skipped.Success, Is.True, skipped.Message);
        Assert.That(await IsResignedAsync(leaving), Is.True);
    }

    [Test]
    public async Task Resign_SkipMiljoeteam_DoesNotExcuseARequiredGap()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Adhoc, scene.PropertyId, scene.TagId);

        var result = await Sut().ResignAsync(scene.Leaving.SiteId,
            new WorkerResignModel { ResignedAt = ResignedAt, SkipMiljoeteam = true });

        Assert.That(result.Success, Is.False);
        Assert.That(result.Model!.Coverage!.Gaps.Single().Kind, Is.EqualTo(WorkerCoverageGapKinds.Required));
        Assert.That(await IsResignedAsync(scene.Leaving), Is.False);
    }

    private WorkerSaveModel Redigér(Worker w, List<int> propertyIds, List<int> tagIds) => new()
    {
        FirstName = "Jane", LastName = w.LastName, Email = w.Email, LanguageCode = "da",
        EmployeeNo = Guid.NewGuid().ToString("N")[..8], PropertyIds = propertyIds, TagIds = tagIds
    };

    [Test]
    public async Task Update_TakingTheGroupOff_MakesTheGap_AndATakeoverMovesItFirst()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);
        var successor = await CreateWorkerAsync();
        var model = Redigér(scene.Leaving, [scene.PropertyId], []);

        var asked = await Sut().UpdateAsync(scene.Leaving.SiteId, model);
        Assert.That(asked.Success, Is.False);
        Assert.That(asked.Message, Is.Empty);
        Assert.That(asked.Model!.Coverage!.Gaps.Single().TagId, Is.EqualTo(scene.TagId));
        Assert.That(await StoredTagIdsAsync(scene.Leaving), Does.Contain(scene.TagId), "nothing written");

        model.Takeovers = [Takeover(scene, successor.SiteId)];
        var saved = await Sut().UpdateAsync(scene.Leaving.SiteId, model);

        Assert.That(saved.Success, Is.True, saved.Message);
        Assert.Multiple(async () =>
        {
            Assert.That(await StoredTagIdsAsync(successor), Does.Contain(scene.TagId));
            Assert.That(await StoredTagIdsAsync(scene.Leaving), Does.Not.Contain(scene.TagId));
        });
    }

    [Test]
    public async Task Update_TakingThePropertyOff_MakesTheGap()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Rollout, scene.PropertyId, scene.TagId);
        var other = await PropertyAsync();
        await LinkAsync(other.Id, scene.Leaving.SiteId);

        var asked = await Sut().UpdateAsync(scene.Leaving.SiteId, Redigér(scene.Leaving, [other.Id], [scene.TagId]));

        Assert.That(asked.Success, Is.False);
        Assert.That(asked.Model!.Coverage!.Gaps.Single().PropertyId, Is.EqualTo(scene.PropertyId));
        Assert.That(await HasAccessAsync(scene.Leaving, scene.PropertyId), Is.True, "nothing written");
    }

    [Test]
    public async Task Update_ThatR9Refuses_MovesNothing()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);
        var successor = await CreateWorkerAsync();
        var model = Redigér(scene.Leaving, [scene.PropertyId], []);
        model.RoleId = int.MaxValue;
        model.Takeovers = [Takeover(scene, successor.SiteId)];

        var refusal = await RefusalAsync(() => Sut().UpdateAsync(scene.Leaving.SiteId, model));

        Assert.That(refusal, Does.Contain(ComplianceWorkerErrors.RoleNotFound));
        Assert.That(await StoredTagIdsAsync(successor), Is.Empty);
    }

    [Test]
    public async Task OldPage_ResignOfTheLastMember_IsUnchanged()
    {
        var scene = await SceneAsync();
        await DutyAsync(Source.Control, scene.PropertyId, scene.TagId);

        // As R9 sends it: resigned, with no groups. The old path knows nothing of coverage.
        var result = await UpdateAsync(scene.Leaving, Admin, tags: [], resigned: true);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await IsResignedAsync(scene.Leaving), Is.True);
    }
}
