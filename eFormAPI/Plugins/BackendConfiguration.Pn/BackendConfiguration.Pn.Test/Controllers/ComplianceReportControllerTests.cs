// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

public class ComplianceReportControllerTests
{
    private static ComplianceReportController Sut(ITailBiteComplianceReportService tailBite) => new(
        Substitute.For<IBackendConfigurationComplianceReportService>(),
        Substitute.For<IBackendConfigurationComplianceExportService>(),
        tailBite);

    [Test]
    public async Task TailBite_PassesTheRequestThrough_AndReturnsTheReport()
    {
        var request = new ComplianceReportRequestModel();
        var report = new TailBiteComplianceReport(Array.Empty<TailBiteReportOutbreak>(), new TailBiteReportTotals(0, 0, 0, 0, 0, 0));
        var service = Substitute.For<ITailBiteComplianceReportService>();
        service.BuildAsync(request).Returns(report);

        var res = await Sut(service).TailBite(request);

        Assert.That(res.Success, Is.True);
        Assert.That(res.Model, Is.SameAs(report));
        await service.Received(1).BuildAsync(request);
    }

    [Test]
    // Null model = the caller sees no Halebid section; still a successful result, so the web shows nothing and no error.
    public async Task TailBite_NoSection_IsASuccessWithANullModel()
    {
        var request = new ComplianceReportRequestModel();
        var service = Substitute.For<ITailBiteComplianceReportService>();
        service.BuildAsync(request).Returns((TailBiteComplianceReport?)null);

        var res = await Sut(service).TailBite(request);

        Assert.That(res.Success, Is.True);
        Assert.That(res.Model, Is.Null);
    }

    [Test]
    public async Task TailBite_NullBody_IsAFailedResult_WithoutCallingTheService()
    {
        var service = Substitute.For<ITailBiteComplianceReportService>();

        var res = await Sut(service).TailBite(null!);

        Assert.That(res.Success, Is.False);
        Assert.That(res.Message, Is.EqualTo("Request body is required."));
        await service.DidNotReceiveWithAnyArgs().BuildAsync(default!);
    }

    [Test]
    public void TailBite_IsAPostOnTheReportPrefix()
    {
        var action = typeof(ComplianceReportController).GetMethod(nameof(ComplianceReportController.TailBite))!;
        Assert.That(action.GetCustomAttributes<HttpPostAttribute>().Single().Template, Is.EqualTo("tail-bite"));
        Assert.That(typeof(ComplianceReportController).GetCustomAttribute<RouteAttribute>()!.Template,
            Is.EqualTo("api/backend-configuration-pn/compliance-report"));
    }
}
