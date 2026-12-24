#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>Visible adhoc push is on by default, and switched on once per tenant behind a marker (D3).</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocPushDefaultsTests : TestBaseSetup
{
    private static readonly string[] Names =
    [
        AdhocSettings.DispatchPushEnabledName,
        AdhocSettings.ReminderPushEnabledName,
        AdhocSettings.PushDefaultsAppliedAtName,
    ];

    private static readonly DateTimeOffset Now = new(2026, 12, 24, 10, 30, 0, TimeSpan.Zero);

    [SetUp]
    public async Task ClearRows()
    {
        foreach (var name in Names)
        {
            await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, name, null);
        }
    }

    private Task<string?> ValueAsync(string name) =>
        BackendConfigurationPnDbContext!.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == name).Select(x => x.Value).SingleOrDefaultAsync();

    [Test]
    public async Task Dispatch_push_is_on_when_the_row_is_missing()
    {
        var db = BackendConfigurationPnDbContext!;
        Assert.That(await AdhocSettings.IsDispatchPushEnabledAsync(db), Is.True);

        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.DispatchPushEnabledName, "false");
        Assert.That(await AdhocSettings.IsDispatchPushEnabledAsync(db), Is.False);

        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.DispatchPushEnabledName, "junk");
        Assert.That(await AdhocSettings.IsDispatchPushEnabledAsync(db), Is.True);
    }

    [Test]
    public async Task First_run_overwrites_false_and_writes_the_marker()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.DispatchPushEnabledName, "false");
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.ReminderPushEnabledName, "false");

        var applied = await AdhocPushDefaults.RunIfNeededAsync(db, new FakeTimeProvider(Now));

        Assert.That(applied, Is.True);
        Assert.That(await ValueAsync(AdhocSettings.DispatchPushEnabledName), Is.EqualTo("true"));
        Assert.That(await ValueAsync(AdhocSettings.ReminderPushEnabledName), Is.EqualTo("true"));
        var marker = DateTime.Parse((await ValueAsync(AdhocSettings.PushDefaultsAppliedAtName))!,
            CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        Assert.That(new DateTimeOffset(marker), Is.EqualTo(Now));
    }

    [Test]
    public async Task First_run_on_a_tenant_without_rows_inserts_them()
    {
        var db = BackendConfigurationPnDbContext!;

        Assert.That(await AdhocPushDefaults.RunIfNeededAsync(db, new FakeTimeProvider(Now)), Is.True);

        foreach (var name in Names)
        {
            Assert.That(await db.PluginConfigurationValues.CountAsync(x => x.Name == name), Is.EqualTo(1), name);
        }
    }

    [Test]
    public async Task Marker_present_writes_nothing()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.PushDefaultsAppliedAtName, "2026-01-01T00:00:00.0000000Z");
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.DispatchPushEnabledName, "false");
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.ReminderPushEnabledName, "false");

        Assert.That(await AdhocPushDefaults.RunIfNeededAsync(db, new FakeTimeProvider(Now)), Is.False);

        Assert.That(await ValueAsync(AdhocSettings.DispatchPushEnabledName), Is.EqualTo("false"));
        Assert.That(await ValueAsync(AdhocSettings.ReminderPushEnabledName), Is.EqualTo("false"));
    }

    [Test]
    public async Task Two_concurrent_runs_leave_one_row_per_name()
    {
        await using var first = CreateFreshBackendConfigurationDbContext();
        await using var second = CreateFreshBackendConfigurationDbContext();
        var time = new FakeTimeProvider(Now);

        await Task.WhenAll(AdhocPushDefaults.RunIfNeededAsync(first, time),
            AdhocPushDefaults.RunIfNeededAsync(second, time));

        foreach (var name in Names)
        {
            Assert.That(await BackendConfigurationPnDbContext!.PluginConfigurationValues
                .CountAsync(x => x.Name == name), Is.EqualTo(1), name);
        }
    }

    [Test]
    public void Startup_helper_swallows_failures()
    {
        var services = new ServiceCollection()
            .AddScoped<BackendConfigurationPnDbContext>(_ => throw new InvalidOperationException("no db"))
            .AddSingleton<TimeProvider>(new FakeTimeProvider(Now))
            .BuildServiceProvider();

        Assert.DoesNotThrow(() => EformBackendConfigurationPlugin.ApplyAdhocPushDefaultsAtStartup(services));
    }
}
