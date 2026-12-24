#nullable enable
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microting.eFormApi.BasePn.Abstractions;
using NSubstitute;
using BackendConfiguration.Pn.Services.Leder;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>Shared fixture helpers for the Adhoc integration tests (actors, properties, roles, the enforcement switch).</summary>
public static class AdhocTestKit
{
    public const string NewClientVersion = "2.0.0+1";

    /// <summary>
    /// The service over the real database and access resolver. <paramref name="core"/> defaults to a bare substitute
    /// (no SDK: names stay empty), <paramref name="tags"/> to a substitute with no group members.
    /// </summary>
    public static BackendConfigurationAdhocService CreateSut(BackendConfigurationPnDbContext db,
        IEFormCoreService? core = null, IAdhocPhotoStorage? photos = null, IWorkerTagMembershipService? tags = null,
        TimeProvider? clock = null, IAdhocRuleEvaluator? rules = null,
        BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications.IAdhocLeaderEmailResolver?
            leaderEmails = null)
    {
        var access = new AdhocAccessResolver(db);
        tags ??= NoGroups();
        return new(db, new BackendConfigurationUserPropertyAccess(db), core ?? Substitute.For<IEFormCoreService>(),
            photos ?? new FakeAdhocPhotoStorage(), access, tags, new AdhocFolderService(db, access),
            rules ?? new AdhocRuleEvaluator(db, tags), clock, leaderEmails,
            new BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync.AdhocLiveSyncGate(db,
                new Microsoft.Extensions.Caching.Memory.MemoryCache(
                    new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())));
    }

    /// <summary>
    /// Group lookups that answer "no members" with empty collections (a bare substitute answers null, which the
    /// list query dereferences once any group assignment exists in the fixture's database).
    /// </summary>
    public static IWorkerTagMembershipService NoGroups()
    {
        var tags = Substitute.For<IWorkerTagMembershipService>();
        tags.GetTagIdsForSitesByPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(_ => new Dictionary<int, HashSet<int>>());
        tags.GetLiveMemberSiteIdsOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<int>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => new HashSet<int>());
        tags.GetLiveMemberSiteIdsByTagOnPropertyAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => new Dictionary<int, HashSet<int>>());
        tags.GetTagIdsForSitesOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<int>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => new HashSet<int>());
        return tags;
    }

    /// <summary>
    /// Worker groups whose live members on <paramref name="propertyId"/> are <paramref name="membersByTag"/> (tag id →
    /// site ids); no group has a member on any other property. Answers every property-scoped lookup the Adhoc service
    /// makes consistently with that one table.
    /// </summary>
    public static IWorkerTagMembershipService Groups(int propertyId, Dictionary<int, int[]> membersByTag)
    {
        var tags = NoGroups();
        HashSet<int> MembersOf(IEnumerable<int> tagIds) =>
            tagIds.SelectMany(id => membersByTag.GetValueOrDefault(id, [])).ToHashSet();
        HashSet<int> TagsOf(IEnumerable<int> siteIds) =>
            membersByTag.Where(g => g.Value.Intersect(siteIds).Any()).Select(g => g.Key).ToHashSet();

        tags.GetLiveMemberSiteIdsOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), propertyId,
                Arg.Any<CancellationToken>())
            .Returns(ci => MembersOf(ci.Arg<IReadOnlyCollection<int>>()));
        tags.GetLiveMemberSiteIdsByTagOnPropertyAsync(propertyId, Arg.Any<CancellationToken>())
            .Returns(_ => membersByTag.Where(g => g.Value.Length > 0).ToDictionary(g => g.Key, g => g.Value.ToHashSet()));
        tags.GetTagIdsForSitesOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), propertyId,
                Arg.Any<CancellationToken>())
            .Returns(ci => TagsOf(ci.Arg<IReadOnlyCollection<int>>()));
        tags.GetTagIdsForSitesByPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var found = TagsOf(ci.Arg<IReadOnlyCollection<int>>());
                return found.Count == 0
                    ? new Dictionary<int, HashSet<int>>()
                    : new Dictionary<int, HashSet<int>> { [propertyId] = found };
            });
        return tags;
    }

    private static int _nextSiteId = 90000;

    /// <summary>A site id no seeded PropertyWorker row uses, unique across fixtures.</summary>
    public static int NextSiteId() => Interlocked.Increment(ref _nextSiteId);

    /// <summary>
    /// Empties every Adhoc* table (taken from the EF model, so new tables are included). Tasks point at folders and
    /// folders at their parents without cascade, so the FK checks are off for the statement.
    /// </summary>
    public static Task CleanAdhocAsync(BackendConfigurationPnDbContext db)
    {
        var tables = db.Model.GetEntityTypes()
            .Select(e => e.GetTableName())
            .Where(t => t != null && t.StartsWith("Adhoc", StringComparison.Ordinal))
            .Distinct()
            .Select(t => $"DELETE FROM `{t}`;");
#pragma warning disable EF1002 // table names from the EF model, not user input
        return db.Database.ExecuteSqlRawAsync(
            $"SET FOREIGN_KEY_CHECKS = 0; {string.Join(" ", tables)} SET FOREIGN_KEY_CHECKS = 1;");
#pragma warning restore EF1002
    }

    /// <summary>A worker calling from the app; <paramref name="newClient"/> sends the x-adhoc-client-version header.</summary>
    public static AdhocActor Worker(int siteId, bool newClient = false) =>
        AdhocActor.AppWorker(siteId, $"Worker {siteId}", newClient ? NewClientVersion : null);

    /// <summary>A tenant admin on the web, without a site.</summary>
    public static AdhocActor Owner(int userId = 1) => AdhocActor.WebUser(userId, "Owner", true, false);

    /// <summary>A non-admin web user, optionally holding adhoc_enable and working on <paramref name="siteIds"/>.</summary>
    public static AdhocActor WebUser(int userId, bool adhocEnable = false, params int[] siteIds) =>
        AdhocActor.WebUser(userId, "Jane Doe", false, adhocEnable, siteIds);

    public static async Task<Property> CreatePropertyAsync(BackendConfigurationPnDbContext db)
    {
        var property = new Property
        {
            Name = Guid.NewGuid().ToString(),
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        };
        await db.Properties.AddAsync(property);
        await db.SaveChangesAsync();
        return property;
    }

    public static async Task GrantPropertyAccessAsync(BackendConfigurationPnDbContext db, int propertyId, int siteId,
        bool? taskManagementEnabled = true)
    {
        await db.PropertyWorkers.AddAsync(new PropertyWorker
        {
            PropertyId = propertyId,
            WorkerId = siteId,
            TaskManagementEnabled = taskManagementEnabled,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        });
        await db.SaveChangesAsync();
    }

    public static Task MakeLeaderAsync(BackendConfigurationPnDbContext db, int siteId) =>
        LederAssignmentStore.GrantSiteAsync(db, siteId, 1);

    /// <summary>Sets BackendConfigurationSettings:AdhocAccessEnforced (one row, replaced).</summary>
    public static Task SetAccessEnforcedAsync(BackendConfigurationPnDbContext db, bool on) =>
        SetFlagAsync(db, AdhocSettings.AccessEnforcedName, on);

    /// <summary>Sets BackendConfigurationSettings:AdhocWebCreateWithoutRecipientsToDistribute (one row, replaced).</summary>
    public static Task SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext db, bool on) =>
        SetFlagAsync(db, AdhocSettings.WebCreateWithoutRecipientsToDistributeName, on);

    /// <summary>Sets BackendConfigurationSettings:AdhocDispatchPushEnabled (one row, replaced).</summary>
    public static Task SetDispatchPushAsync(BackendConfigurationPnDbContext db, bool on) =>
        SetFlagAsync(db, AdhocSettings.DispatchPushEnabledName, on);

    /// <summary>Sets BackendConfigurationSettings:AdhocDispatchEmailEnabled (one row, replaced).</summary>
    public static Task SetDispatchEmailAsync(BackendConfigurationPnDbContext db, bool on) =>
        SetFlagAsync(db, AdhocSettings.DispatchEmailEnabledName, on);

    private static Task SetFlagAsync(BackendConfigurationPnDbContext db, string name, bool on) =>
        SetSettingAsync(db, name, on ? "true" : "false");

    /// <summary>
    /// Switches "Medarbejdere sender kun opgaver ind" on (through the Regler service, as an Owner): for everyone, or
    /// for <paramref name="groupIds"/> when given.
    /// </summary>
    public static Task EnableSubmitOnlyAsync(BackendConfigurationPnDbContext db, bool appliesToAll = true,
        params int[] groupIds) =>
        new BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules.AdhocRuleService(db,
                new AdhocAccessResolver(db))
            .UpdateSubmitOnlyAsync(Owner(), new BackendConfiguration.Pn.Infrastructure.Models.Adhoc.AdhocRuleUpdateModel
            {
                Enabled = true,
                AppliesToAll = appliesToAll && groupIds.Length == 0,
                GroupIds = [..groupIds],
            });

    /// <summary>Replaces the PluginConfigurationValues row <paramref name="name"/>; null removes it.</summary>
    public static async Task SetSettingAsync(BackendConfigurationPnDbContext db, string name, string? value)
    {
        await db.PluginConfigurationValues.Where(x => x.Name == name).ExecuteDeleteAsync();
        if (value == null)
        {
            return;
        }

        await db.Database.ExecuteSqlRawAsync(
            @"INSERT INTO `PluginConfigurationValues`
                  (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`, `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
              VALUES ({0}, {1}, {2}, {2}, 1, {3}, 1, 1)",
            name, value, DateTime.UtcNow, Constants.WorkflowStates.Created);
    }

    // --- WS-G (sync) helpers ---

    /// <summary>A core helper over a real SDK core (photo uploads write UploadedData).</summary>
    public static IEFormCoreService CoreHelperFor(eFormCore.Core core)
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));
        return coreHelper;
    }

    /// <summary>A new property with employee access for <paramref name="siteIds"/>.</summary>
    public static async Task<int> PropertyWithAsync(BackendConfigurationPnDbContext db, params int[] siteIds)
    {
        var property = await CreatePropertyAsync(db);
        foreach (var siteId in siteIds)
        {
            await GrantPropertyAccessAsync(db, property.Id, siteId);
        }

        return property.Id;
    }

    /// <summary>Rewinds (or sets) a task's UpdatedAt behind the tracker, as the delta tests need.</summary>
    public static Task SetUpdatedAtAsync(BackendConfigurationPnDbContext db, int taskId, DateTime updatedAt) =>
        db.AdhocTasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, updatedAt));

    /// <summary>The gRPC service over the real Adhoc service, as the app signed in as SDK site <paramref name="siteId"/>.</summary>
    public static BackendConfiguration.Pn.Services.GrpcServices.AdhocGrpcService GrpcAs(BackendConfigurationPnDbContext db,
        Microting.EformAngularFrontendBase.Infrastructure.Data.BaseDbContext baseDb, int siteId,
        IEFormCoreService? coreHelper = null, IAdhocPhotoStorage? photos = null, TimeProvider? clock = null,
        IWorkerTagMembershipService? tags = null)
    {
        coreHelper ??= Substitute.For<IEFormCoreService>();
        var resolver = Substitute.For<BackendConfiguration.Pn.Services.GrpcServices.IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(siteId);
        resolver.GetDisplayNameAsync(siteId).Returns($"Worker {siteId}");
        var actorResolver = new AdhocActorResolver(Substitute.For<Microting.eFormApi.BasePn.Abstractions.IUserService>(),
            coreHelper, resolver, baseDb, Substitute.For<Microsoft.AspNetCore.Http.IHttpContextAccessor>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AdhocActorResolver>.Instance, db, clock);
        return new BackendConfiguration.Pn.Services.GrpcServices.AdhocGrpcService(CreateSut(db, coreHelper, photos, tags, clock),
            actorResolver, new AdhocAccessResolver(db), LiveSyncGate(db),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BackendConfiguration.Pn.Services.GrpcServices.AdhocGrpcService>.Instance);
    }

    /// <summary>A real gate over <paramref name="db"/> with its own (empty) cache.</summary>
    public static BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync.IAdhocLiveSyncGate
        LiveSyncGate(BackendConfigurationPnDbContext db) =>
        new BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync.AdhocLiveSyncGate(db,
            new Microsoft.Extensions.Caching.Memory.MemoryCache(
                new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));

    /// <summary>The Settings gRPC service as the app signed in as SDK site <paramref name="siteId"/>.</summary>
    public static BackendConfiguration.Pn.Services.GrpcServices.SettingsGrpcService SettingsAs(
        BackendConfigurationPnDbContext db, int siteId)
    {
        var resolver = Substitute.For<BackendConfiguration.Pn.Services.GrpcServices.IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(siteId);
        return new BackendConfiguration.Pn.Services.GrpcServices.SettingsGrpcService(db, resolver,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BackendConfiguration.Pn.Services.GrpcServices.SettingsGrpcService>.Instance);
    }
}

/// <summary>A gRPC server call context with chosen request headers; everything else at safe defaults.</summary>
public sealed class AdhocCallContext : global::Grpc.Core.ServerCallContext
{
    public AdhocCallContext(string? clientVersion = null)
    {
        if (clientVersion != null)
        {
            RequestHeadersCore.Add(
                BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access.AdhocActorResolver.ClientVersionHeader,
                clientVersion);
        }
    }

    protected override string MethodCore => "test";
    protected override string HostCore => "localhost";
    protected override string PeerCore => "test-peer";
    protected override DateTime DeadlineCore => DateTime.MaxValue;
    protected override global::Grpc.Core.Metadata RequestHeadersCore { get; } = new();
    protected override CancellationToken CancellationTokenCore => CancellationToken.None;
    protected override global::Grpc.Core.Metadata ResponseTrailersCore { get; } = new();
    protected override global::Grpc.Core.Status StatusCore { get; set; }
    protected override global::Grpc.Core.WriteOptions? WriteOptionsCore { get; set; }
    protected override global::Grpc.Core.AuthContext AuthContextCore { get; } =
        new(string.Empty, new Dictionary<string, List<global::Grpc.Core.AuthProperty>>());

    protected override global::Grpc.Core.ContextPropagationToken CreatePropagationTokenCore(
        global::Grpc.Core.ContextPropagationOptions? options) => throw new NotSupportedException();

    protected override Task WriteResponseHeadersAsyncCore(global::Grpc.Core.Metadata responseHeaders) => Task.CompletedTask;
}
