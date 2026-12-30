// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ChemicalInventoryServiceCollectionExtensionsTests
{
    [Test]
    public void AddChemicalInventory_RegistersEveryChemicalService()
    {
        var services = new ServiceCollection();

        services.AddChemicalInventory();

        (Type Service, Type Implementation)[] expected =
        [
            (typeof(IChemicalPermissionService), typeof(ChemicalPermissionService)),
            (typeof(IChemicalRegisterReader), typeof(ChemicalRegisterReader)),
            (typeof(IChemicalNameDirectory), typeof(ChemicalNameDirectory)),
            (typeof(IChemicalInventoryService), typeof(ChemicalInventoryService)),
        ];
        foreach (var (service, implementation) in expected)
        {
            Assert.That(services.Any(d => d.ServiceType == service && d.ImplementationType == implementation), service.Name);
        }

        Assert.That(services.Any(d => d.ServiceType == typeof(IChemicalBaseClient)), "typed HttpClient");
        Assert.That(services.Single(d => d.ServiceType == typeof(TimeProvider)).Lifetime, Is.EqualTo(ServiceLifetime.Singleton));
    }

    [Test]
    public void AddChemicalBaseOptions_BindsTheChemicalBaseSection()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["ChemicalBase:BaseUrl"] = "https://chemicalbase.example",
        }).Build();

        var options = new ServiceCollection().AddChemicalBaseOptions(configuration).BuildServiceProvider()
            .GetRequiredService<IOptions<ChemicalBaseOptions>>().Value;

        Assert.That(options.BaseUrl, Is.EqualTo("https://chemicalbase.example"));
    }
}
