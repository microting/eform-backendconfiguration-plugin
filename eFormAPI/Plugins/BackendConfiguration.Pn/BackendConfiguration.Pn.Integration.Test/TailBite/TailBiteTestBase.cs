using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Time.Testing;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

public abstract class TailBiteTestBase : TestBaseSetup
{
    protected BackendConfigurationPnDbContext Db => BackendConfigurationPnDbContext!;
    protected int PropertyId;
    protected int RuleId;
    protected int RootId, StableAId, SectionId, Pen309Id, Pen310Id, StableBId, Pen501Id;
    protected readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 10, 1, 7, 0, 0, TimeSpan.Zero));
    private eFormCore.Core? _core;

    [SetUp]
    public async Task ResetTailBiteTables()
    {
        var db = BackendConfigurationPnDbContext!;
        foreach (var table in new[] {
            "TailBiteOutbreakLinkVersions","TailBiteOutbreakLinks","TailBiteAssessmentActionVersions","TailBiteAssessmentActions",
            "TailBiteRiskAssessmentVersions","TailBiteRiskAssessments","TailBiteOutbreakVersions","TailBiteOutbreaks",
            "TailBiteRuleVersions","TailBiteRules","TailBiteRegistrationActionVersions","TailBiteRegistrationActions",
            "TailBiteRegistrationPhotoVersions","TailBiteRegistrationPhotos","TailBiteRegistrationLocationVersions","TailBiteRegistrationLocations",
            "TailBiteRegistrationVersions","TailBiteRegistrations","TailBiteActionTypeVersions","TailBiteActionTypes",
            "TailBiteOccupancyVersions","TailBiteOccupancies","PropertyLocationModuleVersions","PropertyLocationModules",
            "PropertyLocationVersions","PropertyLocations",
            "TailBitePropertyVersions","TailBiteProperties",
            "PropertyWorkerVersions","PropertyWorkers","PropertieVersions","Properties" })
        {
            // The areas' parent key is restricted: unhook the children before the rows go.
            if (table == "PropertyLocations") await db.Database.ExecuteSqlRawAsync("UPDATE `PropertyLocations` SET `ParentId` = NULL");
            await db.Database.ExecuteSqlRawAsync($"DELETE FROM `{table}`");
        }
        db.ChangeTracker.Clear();
        var p = new Property { Name = "Ejendom Test" };
        await p.Create(db);
        PropertyId = p.Id;
    }

    // A manager method refuses a missing id exactly like a foreign one, so it cannot be used to probe which ids exist.
    protected static async Task AssertRefusedAlike(Func<Task> missing, Func<Task> foreign)
    {
        await AssertRefused(missing);
        await AssertRefused(foreign);
    }

    protected static async Task AssertRefused(Func<Task> call)
    {
        var e = await Assert.ThrowsAsync<TailBiteForbiddenException>(() => call());
        Assert.That(e!.Message, Is.EqualTo(TailBiteForbiddenException.NotFoundOrNoAccess));
    }

    /// <summary>A plugin context of its own on the fixture database, with the given execution strategy (default: retry on failure) and interceptors.</summary>
    protected BackendConfigurationPnDbContext NewContext(Func<ExecutionStrategyDependencies, IExecutionStrategy>? strategy = null,
        params IInterceptor[] interceptors)
    {
        var connectionString = Db.Database.GetConnectionString()!;
        var options = new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseMySql(connectionString, new MariaDbServerVersion(ServerVersion.AutoDetect(connectionString)), builder =>
            {
                if (strategy is null) builder.EnableRetryOnFailure();
                else builder.ExecutionStrategy(strategy);
            })
            .AddInterceptors(interceptors)
            .Options;
        return new BackendConfigurationPnDbContext(options);
    }

    protected TailBiteAccess NewAccess(BackendConfigurationPnDbContext? db = null)
        => new(db ?? BackendConfigurationPnDbContext!, Substitute.For<IGrpcSiteResolver>(), Substitute.For<ITailBiteWorkerEmailCounter>());

    // A core helper over a real SDK Core, created on first use (photo storage writes SDK UploadedData rows).
    protected IEFormCoreService CoreHelper()
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(async _ => _core ??= await GetCore());
        return coreHelper;
    }

    // Builds: root > Stald A > Sektion 4 > Sti 309, Sti 310 ; root > Stald B > Sti 501
    // The root is the property's PropertyRoot area; Stald A and Stald B are stored without a parent.
    protected async Task SeedTreeAsync(bool enabled = true)
    {
        var db = BackendConfigurationPnDbContext!;
        await new TailBiteProperty { PropertyId = PropertyId, Enabled = enabled, EnabledAt = Clock.GetUtcNow().UtcDateTime }.Create(db);
        async Task<int> Loc(int? parent, string name) => (await AddTailBiteAreaAsync(db, PropertyId, parent, name)).Id;
        RootId = await Loc(null, "Ejendom"); StableAId = await Loc(RootId, "Stald A"); SectionId = await Loc(StableAId, "Sektion 4");
        Pen309Id = await Loc(SectionId, "Sti 309"); Pen310Id = await Loc(SectionId, "Sti 310");
        StableBId = await Loc(RootId, "Stald B"); Pen501Id = await Loc(StableBId, "Sti 501");
        var rule = TailBiteDefaults.DefaultRule(RootId);
        await rule.Create(db);
        RuleId = rule.Id;
    }

    /// <summary>
    /// A Halebid area as the plugin stores it: a shared area with a TailBite row. No parent makes the property's root;
    /// an area directly under a root is stored without a parent.
    /// </summary>
    protected static async Task<PropertyLocation> AddTailBiteAreaAsync(BackendConfigurationPnDbContext db, int propertyId, int? parentId, string name)
    {
        var underRoot = parentId is { } p && await db.PropertyLocations.AnyAsync(x => x.Id == p && x.Kind == PropertyLocationKind.PropertyRoot);
        int? stored = underRoot ? null : parentId;
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = stored, Name = name, QrCode = TailBiteDefaults.NewQrCode(),
            Kind = parentId is null ? PropertyLocationKind.PropertyRoot : TailBiteAreas.KindFor(stored)
        };
        await area.Create(db);
        await new PropertyLocationModule { PropertyLocationId = area.Id, Module = LocationModule.TailBite }.Create(db);
        return area;
    }

    // The SDK site + worker + site-worker triple device-user creation leaves behind; seeded through a post-migration SDK context.
    protected static async Task<int> SeedSdkSiteWithWorkerAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdk, bool resigned)
    {
        var language = await sdk.Languages.FirstAsync();
        var site = new Microting.eForm.Infrastructure.Data.Entities.Site
        {
            Name = $"site-{Guid.NewGuid()}", LanguageId = language.Id, WorkflowState = Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Created
        };
        await sdk.Sites.AddAsync(site);
        await sdk.SaveChangesAsync();
        var worker = new Microting.eForm.Infrastructure.Data.Entities.Worker
        {
            FirstName = "Jane", LastName = "Doe", Email = $"{Guid.NewGuid():N}@example.test", Resigned = resigned,
            ResignedAtDate = resigned ? DateTime.UtcNow.AddDays(-1) : default,
            WorkflowState = Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Created
        };
        await sdk.Workers.AddAsync(worker);
        await sdk.SaveChangesAsync();
        await sdk.SiteWorkers.AddAsync(new Microting.eForm.Infrastructure.Data.Entities.SiteWorker
        {
            SiteId = site.Id, WorkerId = worker.Id, WorkflowState = Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Created
        });
        await sdk.SaveChangesAsync();
        return site.Id;
    }

    protected async Task<PropertyWorker> SeedWorkerAsync(int siteId, bool manager = false)
    {
        var pw = new PropertyWorker { PropertyId = PropertyId, WorkerId = siteId, TailBiteManager = manager };
        await pw.Create(BackendConfigurationPnDbContext!);
        return pw;
    }

    // One registration by site 7 with the given rows; returns it and its row ids in order.
    protected async Task<(TailBiteRegistration Reg, List<int> RowIds)> SeedRegistrationAsync(
        DateTime effectiveAt, bool cancelled, params (int LocationId, int Minor, int Severe)[] rows)
    {
        var db = BackendConfigurationPnDbContext!;
        var reg = new TailBiteRegistration
        {
            PropertyId = PropertyId, SiteId = 7, ClientUuid = Guid.NewGuid(),
            RegisteredAt = effectiveAt, ReceivedAt = effectiveAt, EffectiveAt = effectiveAt,
            CancelledAt = cancelled ? effectiveAt : null, CancelledBySiteId = cancelled ? 7 : null,
            CancelReason = cancelled ? "Registreret på forkert sti" : null
        };
        await reg.Create(db);
        var ids = new List<int>();
        foreach (var (locationId, minor, severe) in rows)
        {
            var row = new TailBiteRegistrationLocation { RegistrationId = reg.Id, PropertyLocationId = locationId, MinorCount = minor, SevereCount = severe };
            await row.Create(db);
            ids.Add(row.Id);
        }
        return (reg, ids);
    }
}
