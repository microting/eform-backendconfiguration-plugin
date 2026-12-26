#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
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
/// "Compliance (ny)" › "Medarbejdere": bulk "Tildel ejendom", "Tildel gruppe" and "Tildel sprog" (R13). Group and
/// property changes run R10's pre-check for every worker of the call at once and move the takeovers first; added access
/// goes through the shared assign service, so a repeated call adds no row. The name starts with a part 2 switch-on
/// prefix (the pre-check reads the rollout and control tables, NewTableGuard) and the namespace is part 8's
/// (WorkerGroupSettings, PartEightTableGuard): neither guard is edited.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleSwitchOnWorkerBulkAssignTests : LederWorkerTestBase
{
    private ICalendarAssignmentReconciliationService _reconciliation = null!;

    /// <summary>Miljøteam is one per tenant database: each test starts without it.</summary>
    [SetUp]
    public async Task ForgetMiljoeteam()
    {
        _reconciliation = Substitute.For<ICalendarAssignmentReconciliationService>();
        await BackendConfigurationPnDbContext!.WorkerGroupSettings.Where(x => x.Kind == WorkerGroupKind.Miljoeteam)
            .ExecuteDeleteAsync();
    }

    private ComplianceWorkerBulkService Sut()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        var saves = new ComplianceWorkersService(AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), localization);
        var coverage = new ComplianceWorkerCoverageService(saves, AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core),
            new WorkerTagMembershipService(LederTestData.CoreHelper(Core), BackendConfigurationPnDbContext!),
            _reconciliation, localization, TestContextLogger<ComplianceWorkerCoverageService>.Instance);
        return new ComplianceWorkerBulkService(coverage, AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), _reconciliation, localization);
    }

    /// <summary>An open Compliance (ny) control for the group on the property: a required duty (R10).</summary>
    private async Task ControlAsync(int propertyId, int tagId)
    {
        var db = BackendConfigurationPnDbContext!;
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = ActorId, UpdatedByUserId = ActorId };
        await set.Create(db);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 0,
            StartHour = 9, Duration = 1, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await rollout.Create(db);
        await new ControlTaskLink
        {
            ControlRolloutId = rollout.Id, PropertyId = propertyId, ControlTemplateId = 1, LocationKey = 0,
            Part = ControlTaskPart.Main, Generation = 1, State = ControlState.Running, AreaRulePlanningId = 1,
            WrittenName = "Kontrol", WrittenWorkerTagId = tagId, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(db);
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

    /// <summary>A worker in <paramref name="tags"/> with access to <paramref name="propertyIds"/>.</summary>
    private async Task<Worker> MemberAsync(List<int> tags, params int[] propertyIds)
    {
        var worker = await CreateWorkerAsync(tags: tags);
        foreach (var propertyId in propertyIds)
        {
            await LinkAsync(propertyId, worker.SiteId);
        }

        return worker;
    }

    private Task<List<int>> LivePropertyIdsAsync(Worker w) =>
        BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .Where(x => x.WorkerId == w.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.PropertyId).OrderBy(x => x).ToListAsync();

    private static WorkerBulkPropertiesModel Properties(string mode, IEnumerable<Worker> workers, params int[] ids) =>
        new() { SiteIds = workers.Select(x => x.SiteId).ToList(), PropertyIds = [.. ids], Mode = mode };

    private static WorkerBulkGroupsModel Groups(string mode, IEnumerable<Worker> workers, params int[] ids) =>
        new() { SiteIds = workers.Select(x => x.SiteId).ToList(), TagIds = [.. ids], Mode = mode };

    private static async Task<string> RefusalAsync(Func<Task> action)
    {
        var e = await Assert.ThrowsAsync<ComplianceRequestException>(async () => await action());
        return string.Join(",", e!.ErrorKeys);
    }

    [Test]
    public async Task Properties_Add_GivesEveryWorkerTheProperty_AndARepeatAddsNoRow()
    {
        var a = await CreateWorkerAsync();
        var b = await CreateWorkerAsync();
        var property = await PropertyAsync();

        var first = await Sut().PropertiesAsync(Properties(WorkerBulkModes.Add, [a, b], property.Id));
        var second = await Sut().PropertiesAsync(Properties(WorkerBulkModes.Add, [a, b], property.Id));

        Assert.That(first.Success && second.Success, Is.True, first.Message + second.Message);
        Assert.That(second.Model!.Results.Select(x => x.Success), Is.EqualTo(new[] { true, true }));
        var rows = await BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .CountAsync(x => x.PropertyId == property.Id && x.WorkflowState != Constants.WorkflowStates.Removed);
        Assert.That(rows, Is.EqualTo(2), "one row per worker");
    }

    [Test]
    public async Task Properties_Replace_TakesTheOtherPropertiesOff()
    {
        var kept = await PropertyAsync();
        var dropped = await PropertyAsync();
        var worker = await MemberAsync([], dropped.Id);

        var result = await Sut().PropertiesAsync(Properties(WorkerBulkModes.Replace, [worker], kept.Id));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model!.Results.Single().Success, Is.True, result.Model.Results.Single().Message);
        Assert.That(await LivePropertyIdsAsync(worker), Is.EqualTo(new[] { kept.Id }));
    }

    [Test]
    public async Task Properties_ReplaceLeavingAGap_IsRefusedWithTheCoverage_ThenATakeoverMovesFirst()
    {
        var kept = await PropertyAsync();
        var dropped = await PropertyAsync();
        var tagId = await SdkTagAsync("Foder");
        var worker = await MemberAsync([tagId], dropped.Id);
        await ControlAsync(dropped.Id, tagId);
        var successor = await CreateWorkerAsync();
        var model = Properties(WorkerBulkModes.Replace, [worker], kept.Id);

        var asked = await Sut().PropertiesAsync(model);

        Assert.Multiple(async () =>
        {
            Assert.That(asked.Success, Is.False);
            Assert.That(asked.Message, Is.Empty, "no toast: the dialog shows the takeover step");
            Assert.That(asked.Model!.Coverage!.Gaps.Single().PropertyId, Is.EqualTo(dropped.Id));
            Assert.That(asked.Model.Coverage.Candidates.Select(x => x.SiteId), Does.Not.Contain(worker.SiteId));
            Assert.That(await LivePropertyIdsAsync(worker), Is.EqualTo(new[] { dropped.Id }), "nothing written");
        });

        model.Takeovers = [new WorkerTakeoverModel { PropertyId = dropped.Id, TagId = tagId, SuccessorSiteId = successor.SiteId }];
        var applied = await Sut().PropertiesAsync(model);

        Assert.That(applied.Success, Is.True, applied.Message);
        Assert.Multiple(async () =>
        {
            Assert.That(await LivePropertyIdsAsync(worker), Is.EqualTo(new[] { kept.Id }));
            Assert.That(await LivePropertyIdsAsync(successor), Does.Contain(dropped.Id), "the successor got access");
            Assert.That(await StoredTagIdsAsync(successor), Does.Contain(tagId), "and the group");
        });
    }

    [Test]
    public async Task Properties_ReplaceOfAWorkerNamedOnAnActiveEvent_IsRefusedBeforeAnyMove()
    {
        var kept = await PropertyAsync();
        var dropped = await PropertyAsync();
        var worker = await MemberAsync([], dropped.Id);
        var other = await CreateWorkerAsync();
        await ActiveEventNamingAsync(dropped.Id, worker.SiteId);

        var result = await Sut().PropertiesAsync(Properties(WorkerBulkModes.Replace, [worker, other], kept.Id));

        Assert.Multiple(async () =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Is.EqualTo("WorkerStillAssignedToEventsCannotUnassignProperty"));
            Assert.That(result.Model!.Results.Select(x => x.SiteId), Is.EqualTo(new[] { worker.SiteId }));
            Assert.That(await LivePropertyIdsAsync(worker), Is.EqualTo(new[] { dropped.Id }), "nothing written");
            Assert.That(await LivePropertyIdsAsync(other), Is.Empty, "not for the other worker either");
        });
    }

    [Test]
    public async Task Properties_ARemovedProperty_IsRefused()
    {
        var worker = await CreateWorkerAsync();
        var removed = await PropertyAsync();
        await removed.Delete(BackendConfigurationPnDbContext!);

        var refusal = await RefusalAsync(() => Sut().PropertiesAsync(Properties(WorkerBulkModes.Add, [worker], removed.Id)));

        Assert.That(refusal, Is.EqualTo(ComplianceWorkerErrors.PropertyNotFound));
    }

    [TestCase(WorkerBulkModes.Add)]
    [TestCase(WorkerBulkModes.Replace)]
    [TestCase(WorkerBulkModes.Remove)]
    public async Task Groups_FollowTheMode(string mode)
    {
        var kept = await SdkTagAsync("Foder");
        var chosen = await SdkTagAsync("Gylle");
        var worker = await CreateWorkerAsync(tags: mode == WorkerBulkModes.Remove ? [kept, chosen] : [kept]);

        var result = await Sut().GroupsAsync(Groups(mode, [worker], chosen));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model!.Results.Single().Success, Is.True, result.Model.Results.Single().Message);
        var expected = mode switch
        {
            WorkerBulkModes.Add => new[] { kept, chosen },
            WorkerBulkModes.Replace => new[] { chosen },
            _ => new[] { kept }
        };
        Assert.That(await StoredTagIdsAsync(worker), Is.EquivalentTo(expected));
    }

    [Test]
    public async Task Groups_RemovingTheLastGroup_IsAllowed_WithTheNoGroupNote()
    {
        var tagId = await SdkTagAsync("Foder");
        var worker = await CreateWorkerAsync(tags: [tagId]);

        var result = await Sut().GroupsAsync(Groups(WorkerBulkModes.Remove, [worker], tagId));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model!.Results.Single().Message, Is.EqualTo(ComplianceWorkerErrors.NoGroup));
        Assert.That(await StoredTagIdsAsync(worker), Is.Empty);
    }

    [Test]
    public async Task Groups_RemovingTheLastMiljoeteamMember_AsksForASuccessor_AndMaySkip()
    {
        var property = await PropertyAsync();
        var miljoeteam = await MiljoeteamAsync();
        var worker = await MemberAsync([miljoeteam], property.Id);
        var model = Groups(WorkerBulkModes.Remove, [worker], miljoeteam);

        var asked = await Sut().GroupsAsync(model);
        Assert.That(asked.Success, Is.False);
        Assert.That(asked.Model!.Coverage!.Gaps.Single().Kind, Is.EqualTo(WorkerCoverageGapKinds.Miljoeteam));
        Assert.That(await StoredTagIdsAsync(worker), Does.Contain(miljoeteam), "nothing written");

        model.SkipMiljoeteam = true;
        var skipped = await Sut().GroupsAsync(model);

        Assert.That(skipped.Success, Is.True, skipped.Message);
        Assert.That(await StoredTagIdsAsync(worker), Is.Empty);
    }

    [Test]
    public async Task Groups_TwoWorkersLosingTheSamePair_OneTakeoverResolvesIt()
    {
        var property = await PropertyAsync();
        var tagId = await SdkTagAsync("Foder");
        var a = await MemberAsync([tagId], property.Id);
        var b = await MemberAsync([tagId], property.Id);
        await ControlAsync(property.Id, tagId);
        var successor = await CreateWorkerAsync();
        var model = Groups(WorkerBulkModes.Remove, [a, b], tagId);

        var asked = await Sut().GroupsAsync(model);
        Assert.That(asked.Model!.Coverage!.Gaps, Has.Count.EqualTo(1), "each would cover the other, but both leave");

        model.Takeovers = [new WorkerTakeoverModel { PropertyId = property.Id, TagId = tagId, SuccessorSiteId = successor.SiteId }];
        var applied = await Sut().GroupsAsync(model);

        Assert.That(applied.Success, Is.True, applied.Message);
        Assert.Multiple(async () =>
        {
            Assert.That(await StoredTagIdsAsync(a), Is.Empty);
            Assert.That(await StoredTagIdsAsync(b), Is.Empty);
            Assert.That(await StoredTagIdsAsync(successor), Does.Contain(tagId));
            Assert.That(await LivePropertyIdsAsync(successor), Does.Contain(property.Id));
        });
    }

    [Test]
    public async Task Groups_ASelectedWorkerAsSuccessor_IsInvalid_AndWritesNothing()
    {
        var property = await PropertyAsync();
        var tagId = await SdkTagAsync("Foder");
        var other = await SdkTagAsync("Gylle");
        var leaving = await MemberAsync([tagId], property.Id);
        // Selected too, but loses nothing in this Fjern: the save would rewrite them and undo the takeover.
        var selected = await MemberAsync([other], property.Id);
        await ControlAsync(property.Id, tagId);
        var model = Groups(WorkerBulkModes.Remove, [leaving, selected], tagId);
        model.Takeovers = [new WorkerTakeoverModel { PropertyId = property.Id, TagId = tagId, SuccessorSiteId = selected.SiteId }];

        var refusal = await RefusalAsync(() => Sut().GroupsAsync(model));

        Assert.That(refusal, Is.EqualTo(ComplianceWorkerErrors.TakeoverInvalid));
        Assert.That(await StoredTagIdsAsync(leaving), Does.Contain(tagId));
        Assert.That(await StoredTagIdsAsync(selected), Is.EqualTo(new[] { other }));
    }

    [Test]
    public async Task Groups_AnUnknownGroup_IsRefused()
    {
        var worker = await CreateWorkerAsync();

        var refusal = await RefusalAsync(() => Sut().GroupsAsync(Groups(WorkerBulkModes.Add, [worker], int.MaxValue)));

        Assert.That(refusal, Is.EqualTo(ComplianceWorkerErrors.BulkGroupNotFound));
    }

    [Test]
    public async Task Language_IsSetOnEveryWorker()
    {
        var a = await CreateWorkerAsync();
        var b = await CreateWorkerAsync();
        var code = await MicrotingDbContext!.Languages.AsNoTracking()
            .Where(x => x.IsActive && x.LanguageCode != "da").OrderBy(x => x.Id).Select(x => x.LanguageCode)
            .FirstAsync();

        var result = await Sut().LanguageAsync(new WorkerBulkLanguageModel
        {
            SiteIds = [a.SiteId, b.SiteId], LanguageCode = code
        });

        Assert.That(result.Success, Is.True, result.Message);
        var rows = await ListAsync();
        Assert.That(Row(rows, a).LanguageCode, Is.EqualTo(code));
        Assert.That(Row(rows, b).LanguageCode, Is.EqualTo(code));
    }

    [Test]
    public async Task Language_AnUnknownCode_IsRefused()
    {
        var worker = await CreateWorkerAsync();

        var refusal = await RefusalAsync(() => Sut().LanguageAsync(new WorkerBulkLanguageModel
        {
            SiteIds = [worker.SiteId], LanguageCode = "xx-XX"
        }));

        Assert.That(refusal, Is.EqualTo(ComplianceWorkerErrors.BulkLanguageInvalid));
    }
}
