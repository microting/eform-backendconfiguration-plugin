#nullable enable
using System;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>The AdhocLiveSyncEnabled gate: off when missing, on for "true", re-read at most every 60 s.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocLiveSyncGateTests : TestBaseSetup
{
    private readonly FakeTimeProvider _time = new();

    private AdhocLiveSyncGate Gate() =>
        new(BackendConfigurationPnDbContext!, new MemoryCache(new MemoryCacheOptions()), _time);

    [SetUp]
    public Task ClearSetting() =>
        AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LiveSyncEnabledName, null);

    [Test]
    public async Task Missing_row_is_off() => Assert.That(await Gate().IsEnabledAsync(), Is.False);

    [Test]
    public async Task True_row_is_on()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LiveSyncEnabledName, "true");
        Assert.That(await Gate().IsEnabledAsync(), Is.True);
    }

    [Test]
    public async Task Value_is_cached_for_60_seconds()
    {
        var gate = Gate();
        Assert.That(await gate.IsEnabledAsync(), Is.False);

        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LiveSyncEnabledName, "true");
        Assert.That(await gate.IsEnabledAsync(), Is.False, "still cached");

        _time.Advance(AdhocLiveSyncGate.Lifetime + TimeSpan.FromSeconds(1));
        Assert.That(await gate.IsEnabledAsync(), Is.True, "re-read after the lifetime");
    }
}
