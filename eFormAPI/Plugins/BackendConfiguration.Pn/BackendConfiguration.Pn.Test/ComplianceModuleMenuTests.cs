#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test;

/// <summary>
/// With the compliance module off, the plugin's menu list is exactly the one recorded before the module existed
/// (TestData/NavigationMenu_Stable.json), so neither the startup menu sync nor the host's template pass writes a row.
/// With it on, the list has one more root link, "Compliance (ny)", at the end.
/// </summary>
[TestFixture]
public class ComplianceModuleMenuTests
{
    private const string E2EId = "backend-configuration-pn-compliance-module";
    private const string Link = "/plugins/backend-configuration-pn/compliance-module/templates";

    private static readonly JsonSerializerOptions RecordingOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true, // ChildItems and the template's Translations are fields
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string Serialize(IEnumerable<PluginMenuItemModel> menu) =>
        JsonSerializer.Serialize(menu.ToList(), RecordingOptions);

    private static string Recording() =>
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "NavigationMenu_Stable.json"))
            .Replace("\r\n", "\n")
            .TrimEnd('\n');

    private static string Name(IEnumerable<PluginMenuTranslationModel> translations, string locale) =>
        translations.Single(t => t.LocaleName == locale).Name;

    [Test]
    public void BuildNavigationMenu_False_EqualsRecordedMenu()
    {
        Assert.That(Serialize(new EformBackendConfigurationPlugin().BuildNavigationMenu(false)), Is.EqualTo(Recording()));
    }

    [Test]
    public void GetNavigationMenu_Null_EqualsRecordedMenu()
    {
        Assert.That(Serialize(new EformBackendConfigurationPlugin().GetNavigationMenu(null!)), Is.EqualTo(Recording()));
    }

    [Test]
    public void BuildNavigationMenu_True_AddsExactlyOneEntry()
    {
        var plugin = new EformBackendConfigurationPlugin();
        var off = plugin.BuildNavigationMenu(false);
        var on = plugin.BuildNavigationMenu(true);

        Assert.That(on, Has.Count.EqualTo(off.Count + 1));
        Assert.That(Serialize(on.Take(off.Count)), Is.EqualTo(Recording()), "every other entry is unchanged");

        var entry = on[^1];
        Assert.Multiple(() =>
        {
            Assert.That(entry.E2EId, Is.EqualTo(E2EId));
            Assert.That(EformBackendConfigurationPlugin.ComplianceModuleMenuE2EId, Is.EqualTo(E2EId));
            Assert.That(entry.Type, Is.EqualTo(MenuItemTypeEnum.Link));
            Assert.That(entry.Link, Is.EqualTo(Link));
            Assert.That(entry.Name, Is.EqualTo("Compliance (new)"));
            Assert.That(entry.ChildItems, Is.Empty);
            Assert.That(entry.Position, Is.GreaterThan(off.Max(x => x.Position)), "last in the root menu");
            Assert.That(entry.MenuTemplate.E2EId, Is.EqualTo(E2EId));
            Assert.That(entry.MenuTemplate.DefaultLink, Is.EqualTo(Link));
            Assert.That(entry.MenuTemplate.Permissions, Is.Empty);
            foreach (var translations in new[] { entry.Translations, entry.MenuTemplate.Translations })
            {
                Assert.That(translations, Has.Count.EqualTo(4));
                Assert.That(Name(translations, LocaleNames.Danish), Is.EqualTo("Compliance (ny)"));
                Assert.That(Name(translations, LocaleNames.English), Is.EqualTo("Compliance (new)"));
                Assert.That(Name(translations, LocaleNames.German), Is.EqualTo("Compliance (neu)"));
                Assert.That(Name(translations, LocaleNames.Ukrainian), Is.EqualTo("Відповідність (нова)"));
            }
        });
    }

    [Test]
    public void GetNavigationMenu_ProviderThrows_EqualsRecordedMenu()
    {
        var provider = Substitute.For<IServiceProvider>();
        provider.GetService(Arg.Any<Type>()).Returns(_ => throw new InvalidOperationException("no database"));

        Assert.That(Serialize(new EformBackendConfigurationPlugin().GetNavigationMenu(provider)), Is.EqualTo(Recording()));
    }

    [Test]
    public void GetNavigationMenu_SwitchOn_AddsTheEntry()
    {
        var databaseName = $"compliance-module-menu-{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddDbContext<BackendConfigurationPnDbContext>(o => o.UseInMemoryDatabase(databaseName));
        using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>();
            db.PluginConfigurationValues.Add(new PluginConfigurationValue
            {
                Name = ComplianceModuleSwitch.SettingName, Value = "true",
                WorkflowState = Constants.WorkflowStates.Created
            });
            db.SaveChanges();
        }

        var menu = new EformBackendConfigurationPlugin().GetNavigationMenu(provider);

        Assert.That(menu[^1].E2EId, Is.EqualTo(E2EId));
        Assert.That(menu.Count(x => x.E2EId == E2EId), Is.EqualTo(1));
    }

    [Test]
    public void SeedDatabaseFlagRead_Throws_CountsAsOff()
    {
        Assert.That(EformBackendConfigurationPlugin.IsComplianceModuleOn(
            () => throw new InvalidOperationException("no database")), Is.False);

        using var off = new BackendConfigurationPnDbContext(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseInMemoryDatabase($"compliance-module-seed-{Guid.NewGuid():N}").Options);
        Assert.That(EformBackendConfigurationPlugin.IsComplianceModuleOn(() => off), Is.False);

        off.PluginConfigurationValues.Add(new PluginConfigurationValue
        {
            Name = ComplianceModuleSwitch.SettingName, Value = "true", WorkflowState = Constants.WorkflowStates.Created
        });
        off.SaveChanges();
        Assert.That(EformBackendConfigurationPlugin.IsComplianceModuleOn(() => off), Is.True);
    }
}
