// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Linq;
using BackendConfiguration.Pn.Services.ChemicalReporting;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using QuestPDF.Infrastructure;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ChemicalReportingServiceCollectionExtensionsTests
{
    [Test]
    public void AddChemicalReporting_RegistersTheReportingServices()
    {
        var services = new ServiceCollection();

        services.AddChemicalReporting();

        (Type Service, Type Implementation)[] expected =
        [
            (typeof(IChemicalDigestPreviewBuilder), typeof(ChemicalDigestPreviewBuilder)),
            (typeof(IChemicalHistoryService), typeof(ChemicalHistoryService)),
            (typeof(IChemicalExportService), typeof(ChemicalExportService)),
        ];
        foreach (var (service, implementation) in expected)
        {
            Assert.That(services.Any(d => d.ServiceType == service && d.ImplementationType == implementation), service.Name);
        }

        Assert.That(services.Single(d => d.ServiceType == typeof(TimeProvider)).Lifetime, Is.EqualTo(ServiceLifetime.Singleton));
    }

    /// <summary>E-08: Microting is within the QuestPDF Community limits; plugin start-up sets it once.</summary>
    [Test]
    [NonParallelizable]
    public void AddChemicalReporting_SetsTheQuestPdfCommunityLicence()
    {
        QuestPDF.Settings.License = null;

        new ServiceCollection().AddChemicalReporting();

        Assert.That(QuestPDF.Settings.License, Is.EqualTo(LicenseType.Community));
    }
}
