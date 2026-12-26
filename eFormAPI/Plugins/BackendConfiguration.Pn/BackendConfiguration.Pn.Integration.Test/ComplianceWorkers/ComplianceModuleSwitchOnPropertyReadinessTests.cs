#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceProperties;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePropertyCard;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.CompliancePropertyCard;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Tag = Microting.eForm.Infrastructure.Data.Entities.Tag;

/// <summary>
/// "Klar til drift" (N5): each of the five items true and false, a ready property, several properties in one call,
/// and 404 for a removed property. The name starts with a part 2 switch-on prefix because the service reads the area
/// and rollout tables (NewTableGuard), and the namespace is part 8's because it reads WorkerGroupSettings
/// (PartEightTableGuard): the fixture passes both guards and neither is edited (R11's pattern).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleSwitchOnPropertyReadinessTests : LederWorkerTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>Miljøteam is one per tenant database: every test starts without it.</summary>
    [SetUp]
    public Task ForgetMiljoeteam() =>
        BackendConfigurationPnDbContext!.WorkerGroupSettings.Where(x => x.Kind == WorkerGroupKind.Miljoeteam)
            .ExecuteDeleteAsync();

    private PropertyReadinessService Sut() =>
        new(BackendConfigurationPnDbContext!, LederTestData.CoreHelper(Core),
            new WorkerTagMembershipService(LederTestData.CoreHelper(Core), BackendConfigurationPnDbContext!));

    private async Task<Dictionary<string, bool>> ItemsAsync(int propertyId)
    {
        var result = await Sut().GetAsync(propertyId);
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Items.Select(x => x.Key), Is.EqualTo(new[]
        {
            PropertyReadinessKeys.MasterData, PropertyReadinessKeys.Areas, PropertyReadinessKeys.Workers,
            PropertyReadinessKeys.Miljoeteam, PropertyReadinessKeys.Controls
        }), "five items, in the card's order (the eBoard item is hidden)");
        return result.Model.Items.ToDictionary(x => x.Key, x => x.Ok);
    }

    private async Task<bool> ItemAsync(int propertyId, string key) => (await ItemsAsync(propertyId))[key];

    private static string Digits(int length) =>
        string.Concat(Guid.NewGuid().ToByteArray().Select(b => (char)('0' + b % 10)))[..length];

    private async Task<Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property> PropertyWithMasterDataAsync()
    {
        var property = await PropertyAsync();
        property.Address = $"Klarvej {Guid.NewGuid():N}";
        property.CHR = Digits(6);
        property.CVR = Digits(8);
        await property.Update(BackendConfigurationPnDbContext!);
        return property;
    }

    private async Task<int> AreaTypeAsync(bool closed = false)
    {
        var type = new AreaType
        {
            Name = $"Type {Guid.NewGuid():N}", NameKey = Guid.NewGuid().ToString("N"),
            Kind = PropertyLocationKind.Stable, Color = "#123456", SortOrder = 1,
            ClosedAt = closed ? DateTime.UtcNow : null
        };
        await type.Create(BackendConfigurationPnDbContext!);
        return type.Id;
    }

    private async Task AreaAsync(int propertyId, int? typeId, bool closed = false)
    {
        await new PropertyLocation
        {
            PropertyId = propertyId, Kind = PropertyLocationKind.Stable, Name = $"Stald {Guid.NewGuid():N}",
            AreaTypeId = typeId, SortOrder = 1, ClosedAt = closed ? DateTime.UtcNow : null
        }.Create(BackendConfigurationPnDbContext!);
    }

    private async Task<int> RolloutAsync(bool removed = false)
    {
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = ActorId, UpdatedByUserId = ActorId };
        await set.Create(BackendConfigurationPnDbContext!);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 0,
            StartHour = 9, Duration = 1, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await rollout.Create(BackendConfigurationPnDbContext!);
        if (removed)
        {
            await rollout.Delete(BackendConfigurationPnDbContext!);
        }

        return rollout.Id;
    }

    private async Task CoverAsync(int rolloutId, int propertyId) =>
        await new ControlRolloutProperty
        {
            ControlRolloutId = rolloutId, PropertyId = propertyId, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(BackendConfigurationPnDbContext!);

    private int _nextTemplateId;

    private async Task ControlAsync(int rolloutId, int propertyId, ControlState state)
    {
        await new ControlTaskLink
        {
            ControlRolloutId = rolloutId, PropertyId = propertyId, ControlTemplateId = ++_nextTemplateId, LocationKey = 0,
            Part = ControlTaskPart.Main, Generation = 1, State = state, WrittenName = "Kontrol",
            LastChange = ControlChange.New, ClosedAt = state == ControlState.Closed ? DateTime.UtcNow : null,
            CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(BackendConfigurationPnDbContext!);
    }

    /// <summary>Miljøteam as R11 leaves it once ensured: a live tag with a live setting of kind Miljøteam.</summary>
    private async Task<int> MiljoeteamAsync()
    {
        var tag = new Tag { Name = $"Miljøteam {Guid.NewGuid():N}"[..30] };
        await tag.Create(MicrotingDbContext!);
        await new WorkerGroupSetting
        {
            TagId = tag.Id, Kind = WorkerGroupKind.Miljoeteam, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(BackendConfigurationPnDbContext!);
        return tag.Id;
    }

    private async Task ResignAsync(Worker worker)
    {
        var workerIds = await MicrotingDbContext!.SiteWorkers.Where(x => x.SiteId == worker.SiteId)
            .Select(x => x.WorkerId).ToListAsync();
        await MicrotingDbContext.Workers.Where(x => workerIds.Contains(x.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Resigned, true));
    }

    [Test]
    public async Task MasterData_NeedsAnAddressChrAndCvr()
    {
        var bare = await PropertyAsync();
        var full = await PropertyWithMasterDataAsync();
        var noCvr = await PropertyWithMasterDataAsync();
        noCvr.CVR = "  ";
        await noCvr.Update(BackendConfigurationPnDbContext!);
        var structured = await PropertyWithMasterDataAsync();
        structured.Address = null;
        structured.Street = "Kortvej 6";
        structured.ZipCode = "7100";
        structured.City = "Vejle";
        await structured.Update(BackendConfigurationPnDbContext!);

        Assert.Multiple(async () =>
        {
            Assert.That(await ItemAsync(bare.Id, PropertyReadinessKeys.MasterData), Is.False, "no address, CHR or CVR");
            Assert.That(await ItemAsync(full.Id, PropertyReadinessKeys.MasterData), Is.True);
            Assert.That(await ItemAsync(noCvr.Id, PropertyReadinessKeys.MasterData), Is.False, "a blank CVR");
            Assert.That(await ItemAsync(structured.Id, PropertyReadinessKeys.MasterData), Is.True,
                "the structured address counts as the address");
        });
    }

    [Test]
    public async Task Areas_CountsWhatTheOverviewCounts()
    {
        var none = await PropertyAsync();
        var counted = await PropertyAsync();
        await AreaAsync(counted.Id, await AreaTypeAsync());
        var notCounted = await PropertyAsync();
        await AreaAsync(notCounted.Id, typeId: null);
        await AreaAsync(notCounted.Id, await AreaTypeAsync(), closed: true);

        Assert.Multiple(async () =>
        {
            Assert.That(await ItemAsync(none.Id, PropertyReadinessKeys.Areas), Is.False);
            Assert.That(await ItemAsync(counted.Id, PropertyReadinessKeys.Areas), Is.True);
            Assert.That(await ItemAsync(notCounted.Id, PropertyReadinessKeys.Areas), Is.False,
                "an untyped and a closed area are not in the Områder column");
        });
    }

    [Test]
    public async Task Workers_NeedAnActiveWorkerWithALiveLink()
    {
        var none = await PropertyAsync();
        var linked = await PropertyAsync();
        await LinkAsync(linked.Id, (await CreateWorkerAsync()).SiteId);
        var removedLink = await PropertyAsync();
        await (await LinkAsync(removedLink.Id, (await CreateWorkerAsync()).SiteId)).Delete(BackendConfigurationPnDbContext!);
        var resigned = await PropertyAsync();
        var leaver = await CreateWorkerAsync();
        await LinkAsync(resigned.Id, leaver.SiteId);
        await ResignAsync(leaver);

        Assert.Multiple(async () =>
        {
            Assert.That(await ItemAsync(none.Id, PropertyReadinessKeys.Workers), Is.False);
            Assert.That(await ItemAsync(linked.Id, PropertyReadinessKeys.Workers), Is.True);
            Assert.That(await ItemAsync(removedLink.Id, PropertyReadinessKeys.Workers), Is.False, "a removed link");
            Assert.That(await ItemAsync(resigned.Id, PropertyReadinessKeys.Workers), Is.False, "a resigned worker");
        });
    }

    [Test]
    public async Task Miljoeteam_Missing_IsFalse_AndTheReadWritesNoSetting()
    {
        var property = await PropertyAsync();
        await LinkAsync(property.Id, (await CreateWorkerAsync()).SiteId);

        var result = await Sut().GetAsync(property.Id);

        Assert.Multiple(async () =>
        {
            Assert.That(result.Model.Items.Single(x => x.Key == PropertyReadinessKeys.Miljoeteam).Ok, Is.False);
            Assert.That(result.Model.MiljoeteamTagId, Is.Null);
            Assert.That(await BackendConfigurationPnDbContext!.WorkerGroupSettings.AsNoTracking()
                    .CountAsync(x => x.Kind == WorkerGroupKind.Miljoeteam), Is.Zero,
                "no Ensure: the read writes nothing");
        });
    }

    [Test]
    public async Task Miljoeteam_NeedsAMemberWithAccessToTheProperty()
    {
        var tagId = await MiljoeteamAsync();
        var covered = await PropertyAsync();
        await LinkAsync(covered.Id, (await CreateWorkerAsync(tags: [tagId])).SiteId);
        var memberElsewhere = await PropertyAsync();
        await LinkAsync(memberElsewhere.Id, (await CreateWorkerAsync()).SiteId);

        var result = await Sut().GetAsync(covered.Id);
        Assert.Multiple(async () =>
        {
            Assert.That(result.Model.Items.Single(x => x.Key == PropertyReadinessKeys.Miljoeteam).Ok, Is.True);
            Assert.That(result.Model.MiljoeteamTagId, Is.EqualTo(tagId));
            Assert.That(await ItemAsync(memberElsewhere.Id, PropertyReadinessKeys.Miljoeteam), Is.False,
                "workers with access, none of them in Miljøteam");
        });
    }

    [Test]
    public async Task Miljoeteam_DeletedOutside_IsFalse()
    {
        var tagId = await MiljoeteamAsync();
        var property = await PropertyAsync();
        await LinkAsync(property.Id, (await CreateWorkerAsync(tags: [tagId])).SiteId);
        await MicrotingDbContext!.Tags.Where(x => x.Id == tagId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));

        var result = await Sut().GetAsync(property.Id);
        Assert.Multiple(() =>
        {
            Assert.That(result.Model.Items.Single(x => x.Key == PropertyReadinessKeys.Miljoeteam).Ok, Is.False);
            Assert.That(result.Model.MiljoeteamTagId, Is.Null);
        });
    }

    [Test]
    public async Task Controls_FollowTheKontrollerTab()
    {
        var none = await PropertyAsync();
        var covered = await PropertyAsync();
        await CoverAsync(await RolloutAsync(), covered.Id);
        var removedRollout = await PropertyAsync();
        var gone = await RolloutAsync(removed: true);
        await CoverAsync(gone, removedRollout.Id);
        await ControlAsync(gone, removedRollout.Id, ControlState.Running);
        var liveControlsOnly = await PropertyAsync();
        await ControlAsync(await RolloutAsync(), liveControlsOnly.Id, ControlState.Running);
        var closedControlsOnly = await PropertyAsync();
        await ControlAsync(await RolloutAsync(), closedControlsOnly.Id, ControlState.Closed);

        Assert.Multiple(async () =>
        {
            Assert.That(await ItemAsync(none.Id, PropertyReadinessKeys.Controls), Is.False);
            Assert.That(await ItemAsync(covered.Id, PropertyReadinessKeys.Controls), Is.True, "a covering rollout");
            Assert.That(await ItemAsync(removedRollout.Id, PropertyReadinessKeys.Controls), Is.False,
                "a removed rollout");
            Assert.That(await ItemAsync(liveControlsOnly.Id, PropertyReadinessKeys.Controls), Is.True,
                "live controls of a live rollout");
            Assert.That(await ItemAsync(closedControlsOnly.Id, PropertyReadinessKeys.Controls), Is.False,
                "closed controls only");
        });
    }

    [Test]
    public async Task AReadyProperty_IsFiveOfFive_AndOneCallAnswersEachPropertyForItself()
    {
        var tagId = await MiljoeteamAsync();
        var ready = await PropertyWithMasterDataAsync();
        await AreaAsync(ready.Id, await AreaTypeAsync());
        await LinkAsync(ready.Id, (await CreateWorkerAsync(tags: [tagId])).SiteId);
        await CoverAsync(await RolloutAsync(), ready.Id);
        var bare = await PropertyAsync();
        var removed = await PropertyAsync();
        await removed.Delete(BackendConfigurationPnDbContext!);

        var rows = new List<PropertyOverviewRow> { new() { Id = ready.Id }, new() { Id = bare.Id } };
        await Sut().FillAsync(rows);
        var all = await Sut().ForPropertiesAsync([ready.Id, bare.Id, removed.Id]);

        Assert.Multiple(() =>
        {
            Assert.That((rows[0].ReadyCount, rows[0].ReadyTotal), Is.EqualTo((5, 5)));
            Assert.That((rows[1].ReadyCount, rows[1].ReadyTotal), Is.EqualTo((0, 5)));
            Assert.That(all.Keys, Is.EquivalentTo(new[] { ready.Id, bare.Id }), "a removed property is left out");
            Assert.That(all[ready.Id].Items.All(x => x.Ok), Is.True);
        });
    }

    [Test]
    public async Task ARemovedProperty_AnswersNotFound()
    {
        var property = await PropertyAsync();
        await property.Delete(BackendConfigurationPnDbContext!);

        var e = await Assert.ThrowsAsync<ComplianceRequestException>(async () => await Sut().GetAsync(property.Id));
        Assert.That(e!.ErrorKeys, Is.EqualTo(new[] { ComplianceLocationErrors.PropertyNotFound }));
    }
}
