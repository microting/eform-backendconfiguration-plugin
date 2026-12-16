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

using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

public class TailBiteOverviewControllerTests
{
    private static ITailBiteAccess AccessWithSite(int siteId = 7)
    {
        var access = Substitute.For<ITailBiteAccess>();
        access.RequireCallerSiteAsync().Returns(siteId);
        return access;
    }

    [Test]
    public async Task Overview_PassesTheResolvedSiteAndTheRange()
    {
        var overview = Substitute.For<ITailBiteOverviewService>();
        var sut = new TailBiteOverviewController(AccessWithSite(), overview);

        await sut.Overview(3, "2026-09-01", "2026-09-30");
        await overview.Received().OverviewAsync(7, 3, "2026-09-01", "2026-09-30");

        await sut.Overview(3);
        await overview.Received().OverviewAsync(7, 3, null, null);
    }

    [Test]
    public async Task Refusal_IsAFailedResultWithTheMessage()
    {
        var overview = Substitute.For<ITailBiteOverviewService>();
        overview.OverviewAsync(7, 3, null, null).Throws(TailBiteForbiddenException.NoAccess());
        var res = await new TailBiteOverviewController(AccessWithSite(), overview).Overview(3);
        Assert.That(res.Success, Is.False);
        Assert.That(res.Message, Is.EqualTo(TailBiteForbiddenException.NotFoundOrNoAccess));
    }

    [Test]
    public async Task UnresolvedCaller_IsRefused_BeforeTheQueryRuns()
    {
        var access = Substitute.For<ITailBiteAccess>();
        access.RequireCallerSiteAsync().Throws(new TailBiteForbiddenException("Caller has no resolvable worker identity."));
        var overview = Substitute.For<ITailBiteOverviewService>();
        var res = await new TailBiteOverviewController(access, overview).Overview(3);
        Assert.That(res.Success, Is.False);
        await overview.DidNotReceiveWithAnyArgs().OverviewAsync(default, default, default, default);
    }

    // A tail-bite manager need not hold any plugin-admin permission: the service checks for a manager of the property.
    [Test]
    public void Overview_CarriesNoPolicy_IsAuthorized_AndRoutedUnderTheTailBitePrefix()
    {
        var action = typeof(TailBiteOverviewController).GetMethod(nameof(TailBiteOverviewController.Overview))!;
        Assert.That(action.GetCustomAttributes<AuthorizeAttribute>(), Is.Empty);
        Assert.That(action.GetCustomAttribute<HttpGetAttribute>()!.Template, Is.EqualTo("properties/{propertyId:int}/overview"));
        Assert.That(typeof(TailBiteOverviewController).GetCustomAttributes<AuthorizeAttribute>(inherit: false), Is.Not.Empty);
        Assert.That(typeof(TailBiteOverviewController).GetCustomAttribute<RouteAttribute>()!.Template,
            Is.EqualTo("api/backend-configuration-pn/tail-bite"));
    }
}
