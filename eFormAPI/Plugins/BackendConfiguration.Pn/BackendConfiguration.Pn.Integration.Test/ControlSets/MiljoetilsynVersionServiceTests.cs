#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;
using BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The "Ny version N af Miljøtilsyn" banner (E5): versions only add set rows (the publisher marks them with
/// <c>AddedInVersion</c>), the banner needs a run of the Miljøtilsyn rollout, "Ikke relevant for os" hides it per
/// customer until a later version, and a live setup element of the rollout (ControlSetupElements, E3) on a new row
/// hides it.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class MiljoetilsynVersionServiceTests : ControlSetsServiceTestBase
{
    private sealed class Shipped(LockedSetDefinition definition) : ILockedSetSource
    {
        public IReadOnlyList<LockedSetDefinition> Load() => [definition];
    }

    private readonly Dictionary<string, int> _templates = new();
    private readonly Dictionary<string, string> _keys = new();

    private static LockedSetEntry Entry(string key, int order) => new(key, ControlAppliesTo.Property, order, null, null);

    private LockedSetDefinition Version(int version, params string[] keys) =>
        new(MiljoetilsynVersionService.SetKey, version, "Miljøtilsyn", "Microtings kontrolprogram",
            keys.Select((key, i) => Entry(_keys[key], i + 1)).ToList());


    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<IMiljoetilsynVersionService, MiljoetilsynVersionService>();
    }

    [SetUp]
    public async Task LockedTemplates()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.PluginConfigurationValues.Where(x => x.Name == MiljoetilsynVersionService.DismissedSettingName)
            .ExecuteDeleteAsync();
        _templates.Clear();
        _keys.Clear();
        // SourceKey is unique over every template the tenant has, so each test gets keys of its own.
        var suffix = Guid.NewGuid().ToString("N")[..8];
        foreach (var (key, name) in new[] { ("vandsystem", "Vandsystem"), ("luft", "Luftrensning"), ("tank", "Gyllebeholder") })
        {
            var id = await TemplateAsync(name, new SeedField("Kontrolleret"));
            var sourceKey = $"e5-{key}-{suffix}";
            await db.ControlTemplates.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SourceKey, sourceKey).SetProperty(x => x.IsLocked, true));
            _templates[key] = id;
            _keys[key] = sourceKey;
        }
    }

    private async Task<int> PublishAsync(LockedSetDefinition definition)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var result = await new LockedSetPublisher(db, new Shipped(definition)).PublishAsync();
        Assert.That(result.MissingTemplateKeys, Is.Empty, "arrange: every template is published");
        return await db.ControlSets.AsNoTracking().Where(x => x.SourceKey == MiljoetilsynVersionService.SetKey)
            .Select(x => x.Id).SingleAsync();
    }

    /// <summary>The Miljøtilsyn set at v1 (Vandsystem), rolled out and run once with its control, then v2 (+ Luft).</summary>
    private async Task<(int SetId, int RolloutId)> RunV1ThenPublishV2Async()
    {
        var setId = await PublishAsync(Version(1, "vandsystem"));
        var rolloutId = await RolloutAsync(setId);
        await RunAsync(rolloutId, DateTime.UtcNow.AddDays(-1));
        await AddControlAsync(rolloutId, _templates["vandsystem"]);
        await PublishAsync(Version(2, "vandsystem", "luft"));
        return (setId, rolloutId);
    }

    private async Task AddControlAsync(int rolloutId, int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await new ControlTaskLink
        {
            ControlRolloutId = rolloutId, PropertyId = PropertyId, ControlTemplateId = templateId, LocationKey = 0,
            Part = ControlTaskPart.Main, Generation = 1, State = ControlState.NotStarted, WrittenName = "Kontrol"
        }.Create(db);
    }

    /// <summary>
    /// The base's SetUp deletes the rollouts and set rows of the fixture, which the setup elements point to (FK
    /// restrict), so the elements a test adds go first.
    /// </summary>
    [TearDown]
    public async Task RemoveSetupElements()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlSetupElementVersions.ExecuteDeleteAsync();
        await db.ControlSetupElements.ExecuteDeleteAsync();
    }

    /// <summary>Ticks the set's row of a template in the Miljøtilsyn setup of the test property (E3's step 1).</summary>
    private async Task<int> AddSetupElementAsync(int setId, int rolloutId, int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rowId = await db.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == setId && x.ControlTemplateId == templateId)
            .Select(x => x.Id).SingleAsync();
        var element = new ControlSetupElement
        {
            ControlRolloutId = rolloutId, PropertyId = PropertyId, ControlSetTemplateId = rowId, LocationKey = 0,
            ControlTemplateId = templateId
        };
        await element.Create(db);
        return element.Id;
    }

    private async Task<MiljoetilsynVersionModel> BannerAsync()
    {
        var result = await RequestAsync((IMiljoetilsynVersionService x) => x.GetAsync());
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task DismissAsync()
    {
        var result = await RequestAsync((IMiljoetilsynVersionService x) => x.DismissAsync());
        Assert.That(result.Success, Is.True, result.Message);
    }

    [Test]
    public async Task Publisher_MarksTheRowsEachVersionAdds()
    {
        var setId = await PublishAsync(Version(1, "vandsystem"));
        await PublishAsync(Version(2, "vandsystem", "luft"));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var rows = await db.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == setId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.SortOrder)
            .Select(x => new { x.ControlTemplateId, x.AddedInVersion })
            .ToListAsync();
        Assert.That(rows.Select(x => (x.ControlTemplateId, x.AddedInVersion)), Is.EqualTo(new[]
        {
            (_templates["vandsystem"], (int?)1), (_templates["luft"], (int?)2)
        }));
    }

    [Test]
    public async Task NewVersionAfterARun_ShowsTheBannerWithTheNewTemplates()
    {
        await RunV1ThenPublishV2Async();

        var banner = await BannerAsync();
        Assert.Multiple(() =>
        {
            Assert.That(banner.Show, Is.True);
            Assert.That(banner.Version, Is.EqualTo(2));
            Assert.That(banner.NewTemplateNames, Is.EqualTo(new[] { "Luftrensning" }));
        });
    }

    [Test]
    public async Task NoRunYet_HidesTheBanner()
    {
        var setId = await PublishAsync(Version(1, "vandsystem"));
        await RolloutAsync(setId);
        await PublishAsync(Version(2, "vandsystem", "luft"));

        var banner = await BannerAsync();
        Assert.That((banner.Show, banner.Version), Is.EqualTo((false, 2)));
    }

    [Test]
    public async Task RowsPublishedBeforeAddedInVersion_HideTheBanner()
    {
        var (setId, _) = await RunV1ThenPublishV2Async();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlSetTemplates.Where(x => x.ControlSetId == setId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AddedInVersion, (int?)null));
        }

        Assert.That((await BannerAsync()).Show, Is.False);
    }

    [Test]
    public async Task Dismiss_HidesItUntilALaterVersionAddsMore()
    {
        await RunV1ThenPublishV2Async();

        await DismissAsync();
        await DismissAsync(); // twice: still one setting row
        Assert.That((await BannerAsync()).Show, Is.False, "dismissed v2");

        await PublishAsync(Version(3, "vandsystem", "luft", "tank"));
        var banner = await BannerAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var stored = await db.PluginConfigurationValues
            .Where(x => x.Name == MiljoetilsynVersionService.DismissedSettingName)
            .Select(x => x.Value).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That((banner.Show, banner.Version), Is.EqualTo((true, 3)), "v3 adds Gyllebeholder");
            Assert.That(banner.NewTemplateNames, Is.EqualTo(new[] { "Gyllebeholder" }));
            Assert.That(stored, Is.EqualTo(new[] { "2" }));
        });
    }

    [Test]
    public async Task ANewRowTickedInTheSetup_HidesTheBanner()
    {
        var (setId, rolloutId) = await RunV1ThenPublishV2Async();
        Assert.That((await BannerAsync()).Show, Is.True, "arrange: shown");

        await AddSetupElementAsync(setId, rolloutId, _templates["luft"]);

        Assert.That((await BannerAsync()).Show, Is.False);
    }

    [Test]
    public async Task AControlOnANewRow_WithoutItsSetupElement_KeepsTheBanner()
    {
        var (_, rolloutId) = await RunV1ThenPublishV2Async();

        await AddControlAsync(rolloutId, _templates["luft"]);

        Assert.That((await BannerAsync()).Show, Is.True, "only the setup (ControlSetupElements) switches a row on");
    }

    [Test]
    public async Task ARemovedSetupElement_OrOneOfAnOldRow_KeepsTheBanner()
    {
        var (setId, rolloutId) = await RunV1ThenPublishV2Async();
        await AddSetupElementAsync(setId, rolloutId, _templates["vandsystem"]);
        var luft = await AddSetupElementAsync(setId, rolloutId, _templates["luft"]);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlSetupElements.Where(x => x.Id == luft)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        Assert.That((await BannerAsync()).Show, Is.True);
    }

    [Test]
    public async Task ARemovedControlOnANewRow_KeepsTheBanner()
    {
        var (_, rolloutId) = await RunV1ThenPublishV2Async();
        await AddControlAsync(rolloutId, _templates["luft"]);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.ControlTemplateId == _templates["luft"])
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        Assert.That((await BannerAsync()).Show, Is.True);
    }

    [Test]
    public async Task NoMiljoetilsynSet_HidesTheBannerAndDismissWritesNothing()
    {
        var banner = await BannerAsync();
        await DismissAsync();

        await using var db = CreateFreshBackendConfigurationDbContext();
        var stored = await db.PluginConfigurationValues
            .CountAsync(x => x.Name == MiljoetilsynVersionService.DismissedSettingName);
        Assert.Multiple(() =>
        {
            Assert.That((banner.Show, banner.Version), Is.EqualTo((false, 0)));
            Assert.That(stored, Is.Zero);
        });
    }
}
