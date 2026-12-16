/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/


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
