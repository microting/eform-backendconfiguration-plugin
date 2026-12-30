// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


#nullable enable
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Services.TailBite;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

public class TailBiteReportsControllerTests
{
    private static ITailBiteAccess AccessWithSite(int siteId = 7)
    {
        var access = Substitute.For<ITailBiteAccess>();
        access.RequireCallerSiteAsync().Returns(siteId);
        return access;
    }

    [Test]
    public async Task Factors_PassesTheResolvedSiteAndMonths_AndWrapsTheReport()
    {
        var reports = Substitute.For<ITailBiteReportsService>();
        var report = new TailBiteFactorReport(default, default, 0, 0, 0, []);
        reports.FactorsAsync(7, 3, 6).Returns(report);

        var res = await new TailBiteReportsController(AccessWithSite(), reports).Factors(3, 6);

        Assert.That(res.Success, Is.True);
        Assert.That(res.Model, Is.SameAs(report));
    }

    [Test]
    public async Task Factors_Refusal_IsAFailedResultWithTheMessage()
    {
        var reports = Substitute.For<ITailBiteReportsService>();
        reports.FactorsAsync(7, 3, 12).Throws(TailBiteForbiddenException.NoAccess());

        var res = await new TailBiteReportsController(AccessWithSite(), reports).Factors(3);

        Assert.That(res.Success, Is.False);
        Assert.That(res.Message, Is.EqualTo(TailBiteForbiddenException.NotFoundOrNoAccess));
    }

    [Test]
    public async Task ActionEffect_PassesTheResolvedSiteAndMonths_AndWrapsTheReport()
    {
        var reports = Substitute.For<ITailBiteReportsService>();
        var report = new TailBiteActionEffectReport(default, default, []);
        reports.ActionEffectAsync(7, 3, 24).Returns(report);

        var res = await new TailBiteReportsController(AccessWithSite(), reports).ActionEffect(3, 24);

        Assert.That(res.Success, Is.True);
        Assert.That(res.Model, Is.SameAs(report));
    }

    [Test]
    public async Task Compare_PassesTheResolvedSiteAndWeeks_AndWrapsTheReport()
    {
        var reports = Substitute.For<ITailBiteReportsService>();
        var report = new TailBiteCompareReport([], []);
        reports.CompareAsync(7, 26).Returns(report);

        var res = await new TailBiteReportsController(AccessWithSite(), reports).Compare(26);

        Assert.That(res.Success, Is.True);
        Assert.That(res.Model, Is.SameAs(report));
    }

    [Test]
    public async Task Compare_ATooShortPeriod_IsAFailedResultWithTheMessage()
    {
        var reports = Substitute.For<ITailBiteReportsService>();
        reports.CompareAsync(7, 3).Throws(new TailBiteValidationException("Weeks must be between 4 and 52."));

        var res = await new TailBiteReportsController(AccessWithSite(), reports).Compare(3);

        Assert.That(res.Success, Is.False);
        Assert.That(res.Message, Is.EqualTo("Weeks must be between 4 and 52."));
    }
}
