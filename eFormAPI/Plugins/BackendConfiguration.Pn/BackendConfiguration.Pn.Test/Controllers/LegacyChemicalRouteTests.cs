// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


using System;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// flutter-chemistry spec §12: the legacy eForm chemical flow is gone. Its
/// ChemicalController served api/chemicals-pn/chemicals/index, which collides
/// with the chemical plugin's own route; new chemical routes live under
/// api/backend-configuration-pn/chemicals/.
/// </summary>
[TestFixture]
public class LegacyChemicalRouteTests
{
    private static readonly Assembly PluginAssembly = typeof(EformBackendConfigurationPlugin).Assembly;

    [Test]
    public void NoControllerServesTheChemicalPluginRoutePrefix()
    {
        var templates = PluginAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>(true).Select(a => a.Template)
                .Concat(t.GetMethods().SelectMany(m => m.GetCustomAttributes<RouteAttribute>(true).Select(a => a.Template))))
            .ToList();

        Assert.That(templates.Where(t => t.StartsWith("api/chemicals-pn", StringComparison.OrdinalIgnoreCase)), Is.Empty);
    }

    [Test]
    public void LegacyChemicalTypesAreGone()
    {
        var names = PluginAssembly.GetTypes().Select(t => t.FullName).ToList();

        Assert.That(names, Has.None.EqualTo("BackendConfiguration.Pn.Controllers.ChemicalController"));
        Assert.That(names, Has.None.EqualTo("BackendConfiguration.Pn.Services.ChemicalService.ChemicalService"));
        Assert.That(names, Has.None.EqualTo("BackendConfiguration.Pn.Messages.ChemicalAreaCreated"));
        Assert.That(names, Has.None.EqualTo("BackendConfiguration.Pn.Infrastructure.Helpers.ChemicalDbContextHelper"));
    }

    [Test]
    public void LegacyChemicalEformTemplatesAreNotShipped()
    {
        var resources = PluginAssembly.GetManifestResourceNames();

        Assert.That(resources, Has.None.Contains("25.01 Registrer produkter"));
        Assert.That(resources, Has.None.Contains("25.02 Vis kemisk produkt"));
    }
}
