#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test.LegacyMigration;

/// <summary>WS-Y Task 5: the request row, the background worker and the admin service, with a fake migrator.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocLegacyMigrationWorkerTests : TestBaseSetup
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

    private FakeMigrator _migrator = null!;
    private ServiceProvider _provider = null!;

    private sealed class FakeMigrator : IAdhocLegacyMigrator
    {
        private int _calls;
        public int Calls => _calls;
        public bool? LastDryRun { get; private set; }
        public Func<AdhocLegacyMigrationReport> Report { get; set; } = () => new AdhocLegacyMigrationReport
        {
            Migrated = 2, InScopeOpen = 2, State = AdhocLegacyMigrationState.Done,
        };

        /// <summary>What the request row held when the migrator started, to prove it was cleared first.</summary>
        public Func<Task>? OnRun { get; set; }

        public async Task<AdhocLegacyMigrationReport> RunAsync(bool dryRun, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            LastDryRun = dryRun;
            if (OnRun != null) await OnRun();
            return Report();
        }
    }

    [SetUp]
    public async Task SetUpWorker()
    {
        var db = BackendConfigurationPnDbContext!;
        foreach (var name in new[]
                 {
                     AdhocSettings.LegacyMigrationRequestName, AdhocSettings.LegacyMigrationReportName,
                     AdhocSettings.LegacyMigratedName,
                 })
        {
            await AdhocTestKit.SetSettingAsync(db, name, null);
        }

        _migrator = new FakeMigrator();
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton<IAdhocLegacyMigrator>(_migrator);
        _provider = services.BuildServiceProvider();
    }

    [TearDown]
    public async Task TearDownWorker() => await _provider.DisposeAsync();

    private AdhocLegacyMigrationWorker Sut() =>
        new(_provider.GetRequiredService<IServiceScopeFactory>(), new FakeTimeProvider(Now),
            NullLogger<AdhocLegacyMigrationWorker>.Instance);

    private async Task<string?> SettingAsync(string name)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return db.PluginConfigurationValues.Where(x => x.Name == name).Select(x => x.Value).SingleOrDefault();
    }

    private async Task<AdhocLegacyMigrationReport?> ReportAsync() =>
        AdhocLegacyMigrationReportJson.TryDeserialize(await SettingAsync(AdhocSettings.LegacyMigrationReportName));

    [Test]
    public async Task NoRequest_DoesNothing()
    {
        var handled = await Sut().RunOnceAsync(CancellationToken.None);

        Assert.That(handled, Is.False);
        Assert.That(_migrator.Calls, Is.EqualTo(0));
        Assert.That(await SettingAsync(AdhocSettings.LegacyMigrationReportName), Is.Null);
    }

    [Test]
    public async Task EmptyRequest_AfterAClear_DoesNothing()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigrationRequestName, "");

        Assert.That(await Sut().RunOnceAsync(CancellationToken.None), Is.False);
        Assert.That(_migrator.Calls, Is.EqualTo(0));
    }

    [Test]
    public async Task RequestRow_DryRun_IsPickedUp_ReportWritten_RowCleared()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigrationRequestName,
            "dryRun");
        string? requestWhileRunning = "unset";
        AdhocLegacyMigrationReport? reportWhileRunning = null;
        _migrator.OnRun = async () =>
        {
            requestWhileRunning = await SettingAsync(AdhocSettings.LegacyMigrationRequestName);
            reportWhileRunning = await ReportAsync();
        };

        Assert.That(await Sut().RunOnceAsync(CancellationToken.None), Is.True);

        Assert.That(_migrator.LastDryRun, Is.True);
        Assert.That(requestWhileRunning, Is.Empty, "cleared before the pass runs");
        Assert.That(reportWhileRunning!.State, Is.EqualTo(AdhocLegacyMigrationState.Running));
        var report = await ReportAsync();
        Assert.That((report!.State, report.Migrated, report.FinishedAt is not null),
            Is.EqualTo((AdhocLegacyMigrationState.Done, 2, true)));
        Assert.That(await SettingAsync(AdhocSettings.LegacyMigrationRequestName), Is.Empty);
        Assert.That(await SettingAsync(AdhocSettings.LegacyMigratedName), Is.Null, "a dry run never sets the flag");
        Assert.That(await Sut().RunOnceAsync(CancellationToken.None), Is.False, "the cleared row is not run again");
        Assert.That(_migrator.Calls, Is.EqualTo(1));
    }

    [Test]
    public async Task RequestRow_Run_SetsMigrated()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigrationRequestName,
            "run");

        await Sut().RunOnceAsync(CancellationToken.None);

        Assert.That(_migrator.LastDryRun, Is.False);
        Assert.That(await SettingAsync(AdhocSettings.LegacyMigratedName), Is.EqualTo("true"));
    }

    [Test]
    public async Task Run_WithFailedFamilies_LeavesMigratedFalse()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigrationRequestName,
            "run");
        _migrator.Report = () => new AdhocLegacyMigrationReport
        {
            Migrated = 1, Failed = 1, FailedFamilyLegacyIds = [11], State = AdhocLegacyMigrationState.Done,
        };

        await Sut().RunOnceAsync(CancellationToken.None);

        Assert.That(await SettingAsync(AdhocSettings.LegacyMigratedName), Is.Null);
        Assert.That((await ReportAsync())!.FailedFamilyLegacyIds, Is.EqualTo(new[] { 11 }));
    }

    [Test]
    public async Task MigratorThrows_ReportStateFailed_NoMigratedFlag()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigrationRequestName,
            "run");
        _migrator.Report = () => throw new InvalidOperationException("boom");

        Assert.That(await Sut().RunOnceAsync(CancellationToken.None), Is.True);

        Assert.That((await ReportAsync())!.State, Is.EqualTo(AdhocLegacyMigrationState.Failed));
        Assert.That(await SettingAsync(AdhocSettings.LegacyMigratedName), Is.Null);
        Assert.That(await SettingAsync(AdhocSettings.LegacyMigrationRequestName), Is.Empty);
    }

    [Test]
    public async Task UnknownRequestValue_IsClearedAndIgnored_WithReportStateFailed()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigrationRequestName,
            "purge");

        await Sut().RunOnceAsync(CancellationToken.None);

        Assert.That(_migrator.Calls, Is.EqualTo(0));
        Assert.That(await SettingAsync(AdhocSettings.LegacyMigrationRequestName), Is.Empty);
        Assert.That((await ReportAsync())!.State, Is.EqualTo(AdhocLegacyMigrationState.Failed));
    }

    [Test]
    public async Task OnePassAtATime_ASecondPollDuringAPassDoesNothing()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigrationRequestName,
            "run");
        var sut = Sut();
        bool? inner = null;
        _migrator.OnRun = async () =>
        {
            await AdhocTestKit.SetSettingAsync(CreateFreshBackendConfigurationDbContext(),
                AdhocSettings.LegacyMigrationRequestName, "run");
            inner = await sut.RunOnceAsync(CancellationToken.None);
        };

        await sut.RunOnceAsync(CancellationToken.None);

        Assert.That(inner, Is.False);
        Assert.That(_migrator.Calls, Is.EqualTo(1));
    }

    [Test]
    public async Task TwoWorkers_RacingForOneRequest_RunTheMigratorOnce()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LegacyMigrationRequestName,
            "run");
        _migrator.OnRun = () => Task.Delay(500);
        // A second pod: its own provider and scope factory, so its in-process guard is not shared.
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton<IAdhocLegacyMigrator>(_migrator);
        await using var otherPod = services.BuildServiceProvider();
        var other = new AdhocLegacyMigrationWorker(otherPod.GetRequiredService<IServiceScopeFactory>(),
            new FakeTimeProvider(Now), NullLogger<AdhocLegacyMigrationWorker>.Instance);

        var handled = await Task.WhenAll(Sut().RunOnceAsync(CancellationToken.None),
            other.RunOnceAsync(CancellationToken.None));

        Assert.That(_migrator.Calls, Is.EqualTo(1));
        Assert.That(handled.Count(h => h), Is.EqualTo(1));
    }

    [Test]
    public async Task StaleRunningReport_IsMarkedFailed_FreshOneIsLeftAlone()
    {
        var db = BackendConfigurationPnDbContext!;
        var stale = new AdhocLegacyMigrationReport
        {
            State = AdhocLegacyMigrationState.Running, StartedAt = Now.UtcDateTime.AddHours(-3),
        };
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LegacyMigrationReportName,
            AdhocLegacyMigrationReportJson.Serialize(stale));

        await Sut().RunOnceAsync(CancellationToken.None);

        var failed = (await ReportAsync())!;
        Assert.That((failed.State, failed.FailureReason),
            Is.EqualTo((AdhocLegacyMigrationState.Failed, "stale (process ended mid-pass)")));

        var fresh = new AdhocLegacyMigrationReport
        {
            State = AdhocLegacyMigrationState.Running, StartedAt = Now.UtcDateTime.AddMinutes(-30),
        };
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LegacyMigrationReportName,
            AdhocLegacyMigrationReportJson.Serialize(fresh));

        await Sut().RunOnceAsync(CancellationToken.None);

        Assert.That((await ReportAsync())!.State, Is.EqualTo(AdhocLegacyMigrationState.Running));
    }

    [Test]
    public async Task AdminService_RequestWritesTheRow_StatusReturnsRequestReportAndFlag()
    {
        var admin = new AdhocAdminService(CreateFreshBackendConfigurationDbContext());

        await admin.RequestLegacyMigrationAsync(true);
        var pending = await admin.LegacyMigrationStatusAsync();
        Assert.That((pending.Request, pending.Report is null, pending.LegacyMigrated), Is.EqualTo(("dryRun", true, false)));

        await admin.RequestLegacyMigrationAsync(false);
        Assert.That(await SettingAsync(AdhocSettings.LegacyMigrationRequestName), Is.EqualTo("run"));
        Assert.That(BackendConfigurationPnDbContext!.PluginConfigurationValues
            .Count(x => x.Name == AdhocSettings.LegacyMigrationRequestName), Is.EqualTo(1), "one row, updated in place");

        await Sut().RunOnceAsync(CancellationToken.None);
        var done = await new AdhocAdminService(CreateFreshBackendConfigurationDbContext()).LegacyMigrationStatusAsync();
        Assert.That((done.Request is null, done.Report!.State, done.LegacyMigrated),
            Is.EqualTo((true, AdhocLegacyMigrationState.Done, true)));
    }
}
