#nullable enable
using System.Linq;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test;

/// <summary>M2: which old entries get which suffix while the compliance module is on.</summary>
[TestFixture]
public class ComplianceModuleLegacyNamesTests
{
    [Test]
    public void Suffix_CoversMedarbejdereEjendommeAndCompliance_InFourLanguages()
    {
        var suffix = EformBackendConfigurationPlugin.LegacyMenuSuffix;

        Assert.That(suffix.E2EIds, Is.EquivalentTo(new[]
        {
            "backend-configuration-pn-property-workers", "backend-configuration-pn-properties",
            "backend-configuration-pn-compliance-report"
        }));
        Assert.That(suffix.ByLocale[LocaleNames.Danish], Is.EqualTo(" (gammel)"));
        Assert.That(suffix.ByLocale[LocaleNames.English], Is.EqualTo(" (old)"));
        Assert.That(suffix.ByLocale[LocaleNames.German], Is.EqualTo(" (alt)"));
        Assert.That(suffix.ByLocale[LocaleNames.Ukrainian], Is.EqualTo(" (старе)"));
        Assert.That(suffix.ByLocale, Has.Count.EqualTo(4));
    }

    [Test]
    public void EveryCoveredEntry_IsARootLinkOfTodaysMenu()
    {
        var today = new EformBackendConfigurationPlugin().BuildNavigationMenu(false);

        foreach (var e2eId in EformBackendConfigurationPlugin.LegacyMenuSuffix.E2EIds)
        {
            Assert.That(today.Count(x => x.E2EId == e2eId), Is.EqualTo(1), e2eId);
        }
    }

    [Test]
    public void TheCoveredLinks_AreExactlyTheCoveredEntriesLinks()
    {
        var today = new EformBackendConfigurationPlugin().BuildNavigationMenu(false);
        var suffix = EformBackendConfigurationPlugin.LegacyMenuSuffix;

        Assert.That(suffix.Links, Is.EquivalentTo(today.Where(x => suffix.E2EIds.Contains(x.E2EId)).Select(x => x.Link)));
    }
}
