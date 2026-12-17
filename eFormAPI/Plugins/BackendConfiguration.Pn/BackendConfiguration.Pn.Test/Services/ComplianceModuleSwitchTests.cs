#nullable enable
using System;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The per-tenant switch of the compliance module: on only for a live row with the value <c>true</c>. A missing,
/// removed or unparsable row is off, so no existing tenant sees anything new.
/// </summary>
[TestFixture]
public class ComplianceModuleSwitchTests
{
    private static BackendConfigurationPnDbContext NewContext() =>
        new(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseInMemoryDatabase($"compliance-module-switch-{Guid.NewGuid():N}")
            .Options);

    private static async Task<BackendConfigurationPnDbContext> ContextWithRow(string? value, string workflowState)
    {
        var db = NewContext();
        db.PluginConfigurationValues.Add(new PluginConfigurationValue
        {
            Name = ComplianceModuleSwitch.SettingName,
            Value = value,
            WorkflowState = workflowState,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            Version = 1
        });
        await db.SaveChangesAsync();
        return db;
    }

    [Test]
    public void SettingName_IsTheAgreedRowName()
    {
        Assert.That(ComplianceModuleSwitch.SettingName,
            Is.EqualTo("BackendConfigurationSettings:ComplianceModuleEnabled"));
    }

    [Test]
    public async Task IsEnabled_IsFalseFor_NoRow()
    {
        await using var db = NewContext();
        Assert.That(await ComplianceModuleSwitch.IsEnabledAsync(db), Is.False);
    }

    [Test]
    public async Task IsEnabled_IsFalseFor_RemovedRowWithTrue()
    {
        await using var db = await ContextWithRow("true", Constants.WorkflowStates.Removed);
        Assert.That(await ComplianceModuleSwitch.IsEnabledAsync(db), Is.False);
    }

    [TestCase("false")]
    [TestCase("\"false\"")]
    [TestCase("\"true\"")]
    [TestCase("garbage")]
    [TestCase("1")]
    [TestCase("")]
    [TestCase(null)]
    public async Task IsEnabled_IsFalseFor(string? value)
    {
        await using var db = await ContextWithRow(value, Constants.WorkflowStates.Created);
        Assert.That(await ComplianceModuleSwitch.IsEnabledAsync(db), Is.False);
    }

    [TestCase("true")]
    [TestCase("True")]
    public async Task IsEnabled_IsTrueFor(string value)
    {
        await using var db = await ContextWithRow(value, Constants.WorkflowStates.Created);
        Assert.That(await ComplianceModuleSwitch.IsEnabledAsync(db), Is.True);
    }

    [Test]
    public async Task IsEnabled_IgnoresOtherSettings()
    {
        await using var db = NewContext();
        db.PluginConfigurationValues.Add(new PluginConfigurationValue
        {
            Name = "BackendConfigurationSettings:SomethingElse",
            Value = "true",
            WorkflowState = Constants.WorkflowStates.Created
        });
        await db.SaveChangesAsync();

        Assert.That(await ComplianceModuleSwitch.IsEnabledAsync(db), Is.False);
    }
}
