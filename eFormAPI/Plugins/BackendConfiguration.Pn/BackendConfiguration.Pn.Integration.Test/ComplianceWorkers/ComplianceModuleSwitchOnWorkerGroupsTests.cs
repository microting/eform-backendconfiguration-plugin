#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkerGroups;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceWorkerGroups;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Tag = Microting.eForm.Infrastructure.Data.Entities.Tag;

/// <summary>
/// "Compliance (ny)" › "Grupper" (R11): groups on SDK tags plus WorkerGroupSetting, Miljøteam on first use (adopted by
/// name once, then followed by id), repair after a delete outside the plugin, add-only standard groups, and
/// "Tildel Miljøteam". The name starts with a part 2 switch-on prefix because the service reads the rollout and
/// control tables (NewTableGuard), and the namespace is part 8's because it writes WorkerGroupSettings
/// (PartEightTableGuard): the fixture passes both guards and neither is edited.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleSwitchOnWorkerGroupsTests : LederWorkerTestBase
{
    /// <summary>
    /// Miljøteam is one per tenant database: every test starts without it, and no live tag is called "Miljøteam".
    /// </summary>
    [SetUp]
    public async Task ForgetMiljoeteam()
    {
        await BackendConfigurationPnDbContext!.WorkerGroupSettings.Where(x => x.Kind == WorkerGroupKind.Miljoeteam)
            .ExecuteDeleteAsync();
        var liveMiljoeteamTagIds = await MicrotingDbContext!.Tags
            .Where(x => x.Name == WorkerGroupNames.Miljoeteam && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Id).ToListAsync();
        // One id at a time with a ready value: EF cannot translate a new name built from the column (x.Id).
        foreach (var id in liveMiljoeteamTagIds)
        {
            await MicrotingDbContext.Tags.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, $"Old Miljøteam {id}"));
        }
    }

    private ComplianceWorkerGroupsService Sut() =>
        new(BackendConfigurationPnDbContext!, LederTestData.CoreHelper(Core),
            new WorkerTagMembershipService(LederTestData.CoreHelper(Core), BackendConfigurationPnDbContext!),
            AdminService(), ServiceCaller(ActorId, isAdmin: true),
            TestContextLogger<ComplianceWorkerGroupsService>.Instance);

    private static string Unique(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..30];

    private async Task<int> LiveTagAsync(string name)
    {
        // As a tag made on another page: a plain SDK row, without a group setting.
        var tag = new Tag { Name = name };
        await tag.Create(MicrotingDbContext!);
        return tag.Id;
    }

    /// <summary>A live rollout (and its set) for the control rows to point at; it uses no group itself.</summary>
    private async Task<int> RolloutAsync()
    {
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = ActorId, UpdatedByUserId = ActorId };
        await set.Create(BackendConfigurationPnDbContext!);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 0,
            StartHour = 9, Duration = 1, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await rollout.Create(BackendConfigurationPnDbContext!);
        return rollout.Id;
    }

    private Task<Tag> TagAsync(int id) => MicrotingDbContext!.Tags.AsNoTracking().SingleAsync(x => x.Id == id);

    private Task<List<WorkerGroupSetting>> LiveMiljoeteamSettingsAsync() =>
        BackendConfigurationPnDbContext!.WorkerGroupSettings.AsNoTracking()
            .Where(x => x.Kind == WorkerGroupKind.Miljoeteam && x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();

    private static async Task<string> RefusalAsync(Func<Task> action)
    {
        var e = await Assert.ThrowsAsync<ComplianceRequestException>(async () => await action());
        return string.Join(",", e!.ErrorKeys);
    }

    [Test]
    public async Task Ensure_CreatesMiljoeteamOnce()
    {
        var first = await Sut().EnsureMiljoeteamAsync(repair: false);
        var second = await Sut().EnsureMiljoeteamAsync(repair: false);

        Assert.Multiple(async () =>
        {
            Assert.That(first.State, Is.EqualTo(MiljoeteamStates.Ok));
            Assert.That(second.TagId, Is.EqualTo(first.TagId), "the second call finds it by id");
            Assert.That((await TagAsync(first.TagId!.Value)).Name, Is.EqualTo(WorkerGroupNames.Miljoeteam));
            Assert.That(await LiveMiljoeteamSettingsAsync(), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Ensure_InParallel_MakesOneMiljoeteam()
    {
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            // Each call on its own plugin context, as two requests would be.
            await using var db = CreateFreshBackendConfigurationDbContext();
            await new ComplianceWorkerGroupsService(db, LederTestData.CoreHelper(Core),
                    new WorkerTagMembershipService(LederTestData.CoreHelper(Core), db), AdminService(),
                    ServiceCaller(ActorId, isAdmin: true), TestContextLogger<ComplianceWorkerGroupsService>.Instance)
                .EnsureMiljoeteamAsync(repair: false);
        }));

        var settings = await LiveMiljoeteamSettingsAsync();
        Assert.That(settings, Has.Count.EqualTo(1));
        var tags = await MicrotingDbContext!.Tags.AsNoTracking()
            .CountAsync(x => x.Name == WorkerGroupNames.Miljoeteam && x.WorkflowState != Constants.WorkflowStates.Removed);
        Assert.That(tags, Is.EqualTo(1), "the lock lets one call create it");
    }

    [Test]
    public async Task Ensure_AdoptsAnExistingTagByName_ThenFollowsItsIdAfterARename()
    {
        var existing = await LiveTagAsync("miljøteam ");

        var adopted = await Sut().EnsureMiljoeteamAsync(repair: false);
        Assert.That(adopted.TagId, Is.EqualTo(existing), "adopted by name, ignoring case and spaces");

        // A rename in the host's "Redigér etiketter", and a new tag that now carries the name.
        await MicrotingDbContext!.Tags.Where(x => x.Id == existing)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "Miljø-team"));
        var newcomer = await LiveTagAsync(WorkerGroupNames.Miljoeteam);

        var after = await Sut().EnsureMiljoeteamAsync(repair: false);
        Assert.Multiple(() =>
        {
            Assert.That(after.TagId, Is.EqualTo(existing), "looked up by id, not by name again");
            Assert.That(after.Name, Is.EqualTo("Miljø-team"));
            Assert.That(after.TagId, Is.Not.EqualTo(newcomer));
        });
    }

    [Test]
    public async Task DeletedOutside_EnsureWritesNothing_RepairMakesANewOne()
    {
        var made = await Sut().EnsureMiljoeteamAsync(repair: false);
        await MicrotingDbContext!.Tags.Where(x => x.Id == made.TagId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));

        var seen = await Sut().EnsureMiljoeteamAsync(repair: false);
        Assert.That(seen.State, Is.EqualTo(MiljoeteamStates.DeletedOutside));
        Assert.That((await LiveMiljoeteamSettingsAsync()).Single().TagId, Is.EqualTo(made.TagId),
            "nothing is re-created without the admin's click");

        var repaired = await Sut().EnsureMiljoeteamAsync(repair: true);
        Assert.Multiple(async () =>
        {
            Assert.That(repaired.State, Is.EqualTo(MiljoeteamStates.Ok));
            Assert.That(repaired.TagId, Is.Not.EqualTo(made.TagId), "a new tag, the removed one is not revived");
            Assert.That((await LiveMiljoeteamSettingsAsync()).Single().TagId, Is.EqualTo(repaired.TagId));
        });
    }

    [Test]
    public async Task Miljoeteam_RefusesRenameDeleteAndMembers_ButSavesItsDescription()
    {
        var made = await Sut().EnsureMiljoeteamAsync(repair: false);
        var tagId = made.TagId!.Value;
        var worker = await CreateWorkerAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(await RefusalAsync(() => Sut().UpdateAsync(tagId, new WorkerGroupSaveModel { Name = "Andet navn" })),
                Is.EqualTo(ComplianceWorkerGroupErrors.Locked));
            Assert.That(await RefusalAsync(() => Sut().DeleteAsync(tagId)), Is.EqualTo(ComplianceWorkerGroupErrors.Locked));
            Assert.That(await RefusalAsync(() => Sut().SetMemberAsync(tagId, worker.SiteId, member: true)),
                Is.EqualTo(ComplianceWorkerGroupErrors.Locked));
        });

        await Sut().UpdateAsync(tagId, new WorkerGroupSaveModel { Name = made.Name, Description = " Lovpligtige opgaver " });
        var row = (await Sut().ListAsync()).Groups.Single(x => x.TagId == tagId);
        Assert.Multiple(() =>
        {
            Assert.That(row.Locked, Is.True);
            Assert.That(row.Kind, Is.EqualTo(WorkerGroupKinds.Miljoeteam));
            Assert.That(row.Description, Is.EqualTo("Lovpligtige opgaver"));
        });
    }

    [Test]
    public async Task Create_ListsTheEmptyGroup_AndRefusesTheSameNameIgnoringCase()
    {
        var name = Unique("Foderhold");
        var created = await Sut().CreateAsync(new WorkerGroupSaveModel { Name = $" {name} ", Description = "Fodring" });

        var row = (await Sut().ListAsync()).Groups.Single(x => x.TagId == created.TagId);
        Assert.Multiple(async () =>
        {
            Assert.That(row.Name, Is.EqualTo(name), "trimmed");
            Assert.That(row.Description, Is.EqualTo("Fodring"));
            Assert.That(row.Members, Is.Empty, "an empty group made here is listed");
            Assert.That(await RefusalAsync(() => Sut().CreateAsync(new WorkerGroupSaveModel { Name = name.ToUpperInvariant() })),
                Is.EqualTo(ComplianceWorkerGroupErrors.NameInUse));
            Assert.That(await RefusalAsync(() => Sut().CreateAsync(new WorkerGroupSaveModel { Name = "  " })),
                Is.EqualTo(ComplianceWorkerGroupErrors.NameRequired));
        });
    }

    [Test]
    public async Task Create_ATemplateTagsNameDoesNotBlockAGroup()
    {
        var name = Unique("Skabelonetiket");
        await LiveTagAsync(name);

        var created = await Sut().CreateAsync(new WorkerGroupSaveModel { Name = name });

        Assert.That(created.TagId, Is.GreaterThan(0), "names are unique among groups only (ruling R11)");
    }

    [Test]
    public async Task Members_GoThroughTheSharedSave_AndDeleteWaitsUntilTheGroupIsEmpty()
    {
        var created = await Sut().CreateAsync(new WorkerGroupSaveModel { Name = Unique("Vaskehold") });
        var worker = await CreateWorkerAsync();

        await Sut().SetMemberAsync(created.TagId, worker.SiteId, member: true);
        Assert.That(await StoredTagIdsAsync(worker), Does.Contain(created.TagId), "SiteTags written by UpdateDeviceUser");
        Assert.That((await Sut().ListAsync()).Groups.Single(x => x.TagId == created.TagId).Members.Select(x => x.SiteId),
            Is.EqualTo(new[] { worker.SiteId }));
        Assert.That(await RefusalAsync(() => Sut().DeleteAsync(created.TagId)), Is.EqualTo(ComplianceWorkerGroupErrors.NotEmpty));

        await Sut().SetMemberAsync(created.TagId, worker.SiteId, member: false);
        Assert.That(await StoredTagIdsAsync(worker), Does.Not.Contain(created.TagId));

        await Sut().DeleteAsync(created.TagId);
        Assert.Multiple(async () =>
        {
            Assert.That((await TagAsync(created.TagId)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
            Assert.That((await Sut().ListAsync()).Groups.Select(x => x.TagId), Does.Not.Contain(created.TagId));
        });
    }

    [Test]
    public async Task Delete_IsRefusedWhileARolloutUsesTheGroup()
    {
        var created = await Sut().CreateAsync(new WorkerGroupSaveModel { Name = Unique("Rulleudhold") });
        var property = await PropertyAsync();
        await new ControlRolloutProperty
        {
            ControlRolloutId = await RolloutAsync(), PropertyId = property.Id, WorkerTagId = created.TagId,
            CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(BackendConfigurationPnDbContext!);

        Assert.That(await RefusalAsync(() => Sut().DeleteAsync(created.TagId)), Is.EqualTo(ComplianceWorkerGroupErrors.InUse));
    }

    [Test]
    public async Task List_ShowsOpenControlsPerPropertyWithTheMembersThere()
    {
        var created = await Sut().CreateAsync(new WorkerGroupSaveModel { Name = Unique("Kontrolhold") });
        var property = await PropertyAsync();
        var onProperty = await CreateWorkerAsync(tags: [created.TagId]);
        await CreateWorkerAsync(tags: [created.TagId]); // a member without access to the property
        await LinkAsync(property.Id, onProperty.SiteId);
        var rolloutId = await RolloutAsync();
        foreach (var state in new[] { ControlState.Running, ControlState.NotStarted, ControlState.Closed })
        {
            await new ControlTaskLink
            {
                ControlRolloutId = rolloutId, PropertyId = property.Id, ControlTemplateId = (int)state,
                LocationKey = 0, Part = ControlTaskPart.Main, Generation = 1, State = state, AreaRulePlanningId = 1,
                WrittenName = "Kontrol", WrittenWorkerTagId = created.TagId,
                CreatedByUserId = ActorId, UpdatedByUserId = ActorId
            }.Create(BackendConfigurationPnDbContext!);
        }

        var row = (await Sut().ListAsync()).Groups.Single(x => x.TagId == created.TagId);

        var open = row.OpenTasks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Members, Has.Count.EqualTo(2));
            Assert.That(open.PropertyId, Is.EqualTo(property.Id));
            Assert.That(open.Count, Is.EqualTo(2), "a closed control is not open");
            Assert.That(open.Members.Select(x => x.SiteId), Is.EqualTo(new[] { onProperty.SiteId }),
                "only the member with access to the property can solve them");
        });
    }

    [Test]
    public async Task Standard_SkipsExistingNames_CreatesTheRestAndMiljoeteam_DeletesNothing()
    {
        // "Foder" as an existing group (a live member), so it is skipped.
        var foder = (await Sut().ListAsync()).Groups.FirstOrDefault(x => x.Name == "Foder")?.TagId
                    ?? (await Sut().CreateAsync(new WorkerGroupSaveModel { Name = "Foder" })).TagId;
        var before = (await Sut().ListAsync()).Groups.Select(x => x.TagId).ToList();

        var preview = await Sut().StandardPreviewAsync();
        Assert.That(preview.Names.Single(x => x.Name == "Foder").Exists, Is.True);
        Assert.That(preview.Names.Select(x => x.Name), Is.EqualTo(WorkerGroupNames.Standard));

        var result = await Sut().CreateStandardAsync(new StandardGroupsCreateModel { Names = ["Foder", "Gylle", "Mark", "Ukendt"] });

        var after = await Sut().ListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(result.Skipped, Does.Contain("Foder"));
            Assert.That(result.Created, Is.SubsetOf(new[] { "Gylle", "Mark" }), "names outside the list are ignored");
            Assert.That(after.Groups.Select(x => x.TagId), Is.SupersetOf(before), "nothing is deleted");
            Assert.That(after.Groups.Count(x => x.Name == "Foder"), Is.EqualTo(1));
            Assert.That(after.Groups.Select(x => x.Name), Is.SupersetOf(new[] { "Gylle", "Mark" }));
            Assert.That(after.Groups.Count(x => x.Kind == WorkerGroupKinds.Miljoeteam), Is.EqualTo(1), "Miljøteam too");
            Assert.That(foder, Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task Assign_GivesAccessAndMiljoeteam_AndThePropertyLeavesTheBanner()
    {
        var property = await PropertyAsync();
        var worker = await CreateWorkerAsync();
        var before = await Sut().EnsureMiljoeteamAsync(repair: false);
        Assert.That(before.Without.Select(x => x.Id), Does.Contain(property.Id));

        var result = await Sut().AssignMiljoeteamAsync(new MiljoeteamAssignModel
        {
            PropertyId = property.Id, SiteIds = [worker.SiteId]
        });

        var after = await Sut().EnsureMiljoeteamAsync(repair: false);
        Assert.Multiple(async () =>
        {
            Assert.That(result.Names, Has.Count.EqualTo(1));
            Assert.That(await StoredTagIdsAsync(worker), Does.Contain(before.TagId!.Value));
            Assert.That(await BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
                .AnyAsync(x => x.PropertyId == property.Id && x.WorkerId == worker.SiteId
                               && x.WorkflowState != Constants.WorkflowStates.Removed), Is.True,
                "access added through the shared assignment");
            Assert.That(after.Without.Select(x => x.Id), Does.Not.Contain(property.Id));
        });
    }

    [Test]
    public async Task Assign_WithoutWorkers_IsRefused()
    {
        var property = await PropertyAsync();
        await Sut().EnsureMiljoeteamAsync(repair: false);

        Assert.That(await RefusalAsync(() => Sut().AssignMiljoeteamAsync(new MiljoeteamAssignModel
        {
            PropertyId = property.Id, SiteIds = []
        })), Is.EqualTo(ComplianceWorkerGroupErrors.WorkerRequired));
    }
}
