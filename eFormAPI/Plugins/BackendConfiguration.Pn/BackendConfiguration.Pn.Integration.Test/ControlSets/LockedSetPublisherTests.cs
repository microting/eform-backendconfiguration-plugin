#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Data.Common;
using System.Text.Json;
using BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The locked-set publisher with the compliance module on. Templates are seeded rows with a SourceKey and a
/// CheckListId (the set publisher never reads the SDK); the shipped sets come from an in-memory source.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class LockedSetPublisherTests : ComplianceModuleTestBase
{
    private sealed class Shipped(params LockedSetDefinition[] definitions) : ILockedSetSource
    {
        public IReadOnlyList<LockedSetDefinition> Load() => definitions;
    }

    private sealed class CountingCore(Core core) : IEFormCoreService
    {
        public Task<Core> GetCore() => Task.FromResult(core);

        public void LogEvent(string appendText) { }

        public void LogException(string appendText) { }
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }

    private static LockedSetEntry Entry(string key, int order = 1, ControlAppliesTo appliesTo = ControlAppliesTo.Property,
        int? type = null, int? every = null) => new(key, appliesTo, order, type, every);

    private static LockedSetDefinition V1() => new("miljoetilsyn", 1, "Miljøtilsyn", "Microtings kontrolprogram",
        [Entry("vandsystem")]);

    private static LockedSetDefinition V2() => new("miljoetilsyn", 2, "Miljøtilsyn (2)", "Nyt",
        [Entry("vandsystem", 5, ControlAppliesTo.Property, 3, 1), Entry("luft", 2, ControlAppliesTo.EachStable)]);

    private int _nextCheckList = 9000;

    [SetUp]
    public async Task SwitchOnTenant()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTaskLinks.ExecuteDeleteAsync();
        await db.ControlRolloutProperties.ExecuteDeleteAsync();
        await db.ControlRollouts.ExecuteDeleteAsync();
        await db.ControlSetTemplates.ExecuteDeleteAsync();
        await db.ControlSets.ExecuteDeleteAsync();
        await ComplianceTemplateTestKit.CleanAsync(db);
        var on = await CreateService().SetAsync(true);
        Assert.That(on.Success, Is.True, $"arrange: the module is on ({on.Message})");
        await SeedTemplateAsync("vandsystem");
    }

    private async Task<ControlTemplate> SeedTemplateAsync(string key, int? checkListId = null)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var row = new ControlTemplate
        {
            SourceKey = key, CheckListId = checkListId ?? _nextCheckList++, Type = ControlTemplateType.ScheduledControl,
            IsLocked = true, SourceVersion = 1
        };
        await row.Create(db);
        return row;
    }

    private LockedSetPublisher Publisher(ILockedSetSource source, IInterceptor? interceptor = null) =>
        new(CreatePluginContext(interceptor), source);

    private Task<LockedSetPublishResult> PublishAsync(LockedSetDefinition definition) =>
        Publisher(new Shipped(definition)).PublishAsync();

    private async Task<ControlSet> SetAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlSets.AsNoTracking().SingleAsync(x => x.SourceKey == "miljoetilsyn");
    }

    private async Task<List<(string Key, ControlAppliesTo AppliesTo, int SortOrder, int? Type, int? Every)>> EntriesAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rows = await (from e in db.ControlSetTemplates.AsNoTracking()
                where e.WorkflowState != Constants.WorkflowStates.Removed
                join t in db.ControlTemplates.AsNoTracking() on e.ControlTemplateId equals t.Id
                orderby e.SortOrder
                select new { t.SourceKey, e.AppliesTo, e.SortOrder, e.FallbackRepeatType, e.FallbackRepeatEvery })
            .ToListAsync();
        return rows.Select(x => (x.SourceKey, x.AppliesTo, x.SortOrder, x.FallbackRepeatType, x.FallbackRepeatEvery))
            .ToList();
    }

    [Test]
    public async Task Publish_CreatesLockedSetWithVandsystem()
    {
        var result = await PublishAsync(V1());

        var set = await SetAsync();
        Assert.Multiple(async () =>
        {
            Assert.That((result.Created, result.Updated, result.Skipped), Is.EqualTo((1, 0, 0)));
            Assert.That(result.MissingTemplateKeys, Is.Empty);
            Assert.That(set.IsLocked, Is.True);
            Assert.That(set.Name, Is.EqualTo("Miljøtilsyn"));
            Assert.That(set.Description, Is.EqualTo("Microtings kontrolprogram"));
            Assert.That(set.SourceVersion, Is.EqualTo(1));
            Assert.That(set.PublishClaimedAt, Is.Null);
            Assert.That(await EntriesAsync(),
                Is.EqualTo(new[] { ("vandsystem", ControlAppliesTo.Property, 1, (int?)null, (int?)null) }));
        });
    }

    [Test]
    public async Task Publish_Twice_IsANoOp()
    {
        await PublishAsync(V1());
        var counter = new CommandCounter();

        var result = await Publisher(new Shipped(V1()), counter).PublishAsync();

        Assert.Multiple(async () =>
        {
            Assert.That((result.Created, result.Updated, result.Skipped), Is.EqualTo((0, 0, 1)));
            Assert.That(counter.Count, Is.EqualTo(2), "the flag read and one version query");
            Assert.That(await CountRowsAsync("ControlSets"), Is.EqualTo(1));
            Assert.That(await CountRowsAsync("ControlSetTemplates"), Is.EqualTo(1));
        });
    }

    private async Task<int> CountRowsAsync(string table)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return table == "ControlSets"
            ? await db.ControlSets.CountAsync()
            : await db.ControlSetTemplates.CountAsync();
    }

    [Test]
    public async Task Publish_TwoConcurrentRuns_CreateOnce()
    {
        var results = await Task.WhenAll(
            Publisher(new Shipped(V1())).PublishAsync(), Publisher(new Shipped(V1())).PublishAsync());

        Assert.Multiple(async () =>
        {
            Assert.That(results.Sum(x => x.Created), Is.EqualTo(1), "one pod created it");
            Assert.That(results.Sum(x => x.Skipped), Is.EqualTo(1), "the other skipped it");
            Assert.That(await CountRowsAsync("ControlSets"), Is.EqualTo(1));
            Assert.That(await CountRowsAsync("ControlSetTemplates"), Is.EqualTo(1));
            Assert.That((await SetAsync()).SourceVersion, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Publish_MissingTemplateKey_SkippedLogged_VersionNotWritten_ThenCompletedWhenTemplateArrives()
    {
        var definition = V1() with { Templates = [Entry("vandsystem"), Entry("luft", 2)] };

        var first = await PublishAsync(definition);

        var set = await SetAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(first.MissingTemplateKeys, Is.EqualTo(new[] { "luft" }));
            Assert.That(first.Created, Is.EqualTo(1));
            Assert.That(set.SourceVersion, Is.Null, "the version is not written");
            Assert.That(set.PublishClaimedAt, Is.Null, "the claim is released");
            Assert.That((await EntriesAsync()).Select(x => x.Key), Is.EqualTo(new[] { "vandsystem" }));
        });

        // A template whose form is not created yet (CheckListId 0) counts as missing too.
        await SeedTemplateAsync("luft", 0);
        var second = await PublishAsync(definition);
        Assert.That(second.MissingTemplateKeys, Is.EqualTo(new[] { "luft" }), "CheckListId 0 is not ready");

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.SourceKey == "luft")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckListId, 9500));
        }

        var third = await PublishAsync(definition);

        Assert.Multiple(async () =>
        {
            Assert.That(third.MissingTemplateKeys, Is.Empty);
            Assert.That((third.Created, third.Updated), Is.EqualTo((0, 1)));
            Assert.That((await SetAsync()).SourceVersion, Is.EqualTo(1));
            Assert.That((await EntriesAsync()).Select(x => x.Key), Is.EqualTo(new[] { "vandsystem", "luft" }));
        });
    }

    private async Task<string> RolloutSnapshotAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var options = new JsonSerializerOptions { ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles };
        return JsonSerializer.Serialize(new object[]
        {
            await db.ControlRollouts.AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
            await db.ControlRolloutProperties.AsNoTracking().OrderBy(x => x.Id).ToListAsync(),
            await db.ControlTaskLinks.AsNoTracking().OrderBy(x => x.Id).ToListAsync()
        }, options);
    }

    [Test]
    public async Task Publish_V2_UpdatesInPlace_RolloutsAndLinksUntouched()
    {
        await SeedTemplateAsync("luft");
        await PublishAsync(V1());
        var set = await SetAsync();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var rollout = new ControlRollout
            {
                ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = new DateTime(2026, 1, 5),
                DefaultWorkerTagId = 1, StartHour = 8, Duration = 2
            };
            await rollout.Create(db);
            await new ControlRolloutProperty { ControlRolloutId = rollout.Id, PropertyId = 7 }.Create(db);
            await new ControlTaskLink
            {
                ControlRolloutId = rollout.Id, PropertyId = 7, ControlTemplateId = 1, AreaRulePlanningId = 3,
                ItemPlanningId = 4, WrittenName = "Vandsystem", WrittenRepeatType = 3, WrittenRepeatEvery = 1,
                WrittenCheckListId = 5, WrittenWorkerTagId = 1
            }.Create(db);
        }

        var before = await RolloutSnapshotAsync();
        var result = await PublishAsync(V2());

        var after = await SetAsync();
        Assert.Multiple(async () =>
        {
            Assert.That((result.Created, result.Updated), Is.EqualTo((0, 1)));
            Assert.That(after.Id, Is.EqualTo(set.Id), "in place");
            Assert.That(after.Name, Is.EqualTo("Miljøtilsyn (2)"));
            Assert.That(after.Description, Is.EqualTo("Nyt"));
            Assert.That(after.SourceVersion, Is.EqualTo(2));
            Assert.That(await EntriesAsync(), Is.EqualTo(new[]
            {
                ("luft", ControlAppliesTo.EachStable, 2, (int?)null, (int?)null),
                ("vandsystem", ControlAppliesTo.Property, 5, (int?)3, (int?)1)
            }));
            Assert.That(await RolloutSnapshotAsync(), Is.EqualTo(before));
        });

        // A shipped entry that is dropped is removed from the set.
        await PublishAsync(V2() with { Version = 3, Templates = [Entry("luft", 2, ControlAppliesTo.EachStable)] });
        Assert.That((await EntriesAsync()).Select(x => x.Key), Is.EqualTo(new[] { "luft" }));
    }

    private async Task<List<(int Id, string State, int TemplateId)>> RawEntriesAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.ControlSetTemplates.AsNoTracking().OrderBy(x => x.Id).ToListAsync())
            .Select(x => (x.Id, x.WorkflowState, x.ControlTemplateId)).ToList();
    }

    [Test]
    public async Task Publish_EntryWhoseTemplateIsNotFoundThisRun_StaysLive()
    {
        await SeedTemplateAsync("luft");
        var both = V1() with { Templates = [Entry("vandsystem"), Entry("luft", 2)] };
        await PublishAsync(both);
        var before = await RawEntriesAsync();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.SourceKey == "luft")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckListId, 0));
        }

        var result = await PublishAsync(both with { Version = 2 });

        Assert.Multiple(async () =>
        {
            Assert.That(result.MissingTemplateKeys, Is.EqualTo(new[] { "luft" }));
            Assert.That(await RawEntriesAsync(), Is.EqualTo(before), "both entries live, same rows");
        });
    }

    [Test]
    public async Task Publish_RemovedEntryReShipped_IsRevivedNotInserted()
    {
        await SeedTemplateAsync("luft");
        await PublishAsync(V1() with { Templates = [Entry("vandsystem"), Entry("luft", 2)] });
        var before = await RawEntriesAsync();
        await PublishAsync(V1() with { Version = 2, Templates = [Entry("luft", 2)] });
        Assert.That((await RawEntriesAsync()).Select(x => x.State),
            Is.EqualTo(new[] { Constants.WorkflowStates.Removed, Constants.WorkflowStates.Created }), "arrange: removed");

        await PublishAsync(V1() with { Version = 3, Templates = [Entry("vandsystem"), Entry("luft", 2)] });

        Assert.That(await RawEntriesAsync(), Is.EqualTo(before), "same ids, back to created, no new row");
    }

    private async Task SetClaimAsync(DateTime claimedAt)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlSets.Where(x => x.SourceKey == "miljoetilsyn")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PublishClaimedAt, claimedAt));
    }

    [Test]
    public async Task Publish_ClaimHeldByAnotherPod_Skips()
    {
        await PublishAsync(V1());
        await SeedTemplateAsync("luft");
        var claimedAt = DateTime.UtcNow.AddMinutes(-1);
        await SetClaimAsync(claimedAt);

        var result = await PublishAsync(V2());

        var set = await SetAsync();
        Assert.Multiple(() =>
        {
            Assert.That((result.Created, result.Updated, result.Skipped), Is.EqualTo((0, 0, 1)));
            Assert.That(set.SourceVersion, Is.EqualTo(1));
            Assert.That(set.PublishClaimedAt, Is.EqualTo(claimedAt).Within(TimeSpan.FromSeconds(1)));
            Assert.That(set.Name, Is.EqualTo("Miljøtilsyn"), "nothing written");
        });
    }

    [Test]
    public async Task Publish_StaleClaim_IsTakenOver()
    {
        await PublishAsync(V1());
        await SeedTemplateAsync("luft");
        await SetClaimAsync(DateTime.UtcNow.AddMinutes(-11));

        var result = await PublishAsync(V2());

        var set = await SetAsync();
        Assert.Multiple(() =>
        {
            Assert.That((result.Created, result.Updated, result.Skipped), Is.EqualTo((0, 1, 0)));
            Assert.That(set.SourceVersion, Is.EqualTo(2));
            Assert.That(set.PublishClaimedAt, Is.Null);
        });
    }

    [Test]
    public async Task TurningOn_RunsSetsAfterTemplates()
    {
        // Back to a switched-off tenant with no templates or sets, then the real steps, in the wrong order in the list.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlSetTemplates.ExecuteDeleteAsync();
            await db.ControlSets.ExecuteDeleteAsync();
            await ComplianceTemplateTestKit.CleanAsync(db);
        }

        await CreateService().SetAsync(false);
        var core = await GetCore();
        await EnsureLanguageAsync("Dansk", "da");
        await EnsureLanguageAsync("English", "en-US");
        var filler = new TemplateTranslationFiller(
            (text, target) => Task.FromResult(new OperationDataResult<string>(true, "", $"[{target}] {text}")),
            NullLogger<TemplateTranslationFiller>.Instance);
        var templates = new LockedTemplateActivationStep(new LockedTemplatePublisher(CreatePluginContext(),
            new CountingCore(core), new ComplianceFormWriter(), filler, new EmbeddedLockedTemplateSource()));
        var sets = new LockedSetActivationStep(
            new LockedSetPublisher(CreatePluginContext(), new EmbeddedLockedSetSource()));

        var on = await CreateService([sets, templates]).SetAsync(true);

        await using var read = CreateFreshBackendConfigurationDbContext();
        var set = await read.ControlSets.AsNoTracking().SingleAsync(x => x.SourceKey == "miljoetilsyn");
        var entries = await read.ControlSetTemplates.AsNoTracking().Where(x => x.ControlSetId == set.Id).ToListAsync();
        var template = await read.ControlTemplates.AsNoTracking().SingleAsync(x => x.SourceKey == "vandsystem");
        var entry = entries.Single(x => x.ControlTemplateId == template.Id);
        Assert.Multiple(() =>
        {
            Assert.That(on.Success, Is.True, on.Message);
            Assert.That(sets.Order, Is.GreaterThan(templates.Order));
            Assert.That(entries, Has.Count.EqualTo(16));
            Assert.That(set.SourceVersion, Is.EqualTo(2));
            Assert.That(entry.AppliesTo, Is.EqualTo(ControlAppliesTo.Property));
        });
    }

    private async Task EnsureLanguageAsync(string name, string code)
    {
        var language = await MicrotingDbContext!.Languages.FirstOrDefaultAsync(x => x.LanguageCode == code);
        if (language == null)
        {
            await MicrotingDbContext.Languages.AddAsync(new Language { Name = name, LanguageCode = code, IsActive = true });
            await MicrotingDbContext.SaveChangesAsync();
        }
    }
}
