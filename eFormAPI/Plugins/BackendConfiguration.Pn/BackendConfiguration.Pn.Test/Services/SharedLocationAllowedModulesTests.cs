#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Which modules "Områder" offers on an area (spec §2, "closed upward"): at the top what the property offers, below
/// only what the parent also uses, and always what the area already uses, so it can be kept or unticked.
/// </summary>
[TestFixture]
public class SharedLocationAllowedModulesTests
{
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule T = LocationModule.TailBite;
    private const LocationModule K = LocationModule.Chemicals;

    private static IEnumerable<TestCaseData> Cases()
    {
        yield return new TestCaseData(new[] { C, T }, null, Array.Empty<LocationModule>(), new[] { C, T })
            .SetName("AllowedModules_TopLevel_IsAvailable");
        yield return new TestCaseData(new[] { T, C }, new[] { T }, Array.Empty<LocationModule>(), new[] { T })
            .SetName("AllowedModules_Child_IsAvailableAndParent");
        yield return new TestCaseData(new[] { C }, new[] { C, T }, Array.Empty<LocationModule>(), new[] { C })
            .SetName("AllowedModules_Child_ParentRowNotAvailable_NotOffered");
        yield return new TestCaseData(new[] { C }, new[] { C }, new[] { K, T }, new[] { C, T, K })
            .SetName("AllowedModules_OwnRowNotAvailable_StillListed_InEnumOrder");
        yield return new TestCaseData(new[] { C, T }, Array.Empty<LocationModule>(), new[] { T }, new[] { T })
            .SetName("AllowedModules_ParentWithoutRows_OnlyOwn");
    }

    [TestCaseSource(nameof(Cases))]
    public void AllowedModules_Cases(LocationModule[] available, LocationModule[]? parent, LocationModule[] own,
        LocationModule[] expected)
    {
        Assert.That(SharedLocationService.AllowedModules(available, parent, own), Is.EqualTo(expected));
    }

    [Test]
    public void AllowedModules_NeverOffersBoardChemicalsAdhocOrTankTasks_In6a()
    {
        var everything = Enum.GetValues<LocationModule>();
        Assert.Multiple(() =>
        {
            // In 6a the shared-areas switch is never on, so whatever the property and the parent have, only
            // Compliance and (on a property with Halebid) TailBite are offered.
            foreach (var tailBite in new[] { false, true })
            {
                var available = SharedLocationService.AvailableModules(tailBite, sharedAreasOn: false);
                Assert.That(available, Is.EqualTo(tailBite ? new[] { C, T } : new[] { C }), $"tailBite={tailBite}");
                Assert.That(SharedLocationService.AllowedModules(available, null, []), Is.EqualTo(available));
                Assert.That(SharedLocationService.AllowedModules(available, everything, []), Is.EqualTo(available));
            }

            // 6c's switch adds Adhoc and tank tasks; Kemi (6b) and eBoard are never offered.
            var switchedOn = SharedLocationService.AvailableModules(true, sharedAreasOn: true);
            Assert.That(switchedOn, Is.EqualTo(new[] { C, T, LocationModule.Adhoc, LocationModule.TankTasks }));
            Assert.That(switchedOn.Intersect(new[] { K, LocationModule.Board }), Is.Empty);
        });
    }
}
