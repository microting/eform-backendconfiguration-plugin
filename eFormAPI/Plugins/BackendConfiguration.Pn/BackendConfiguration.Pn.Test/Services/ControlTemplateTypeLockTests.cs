#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Roadmap L1: a template's type is locked while it is in use (a live set or a control that is not closed), and a
/// type change is checked in order: the target type first (TemplateTypeNotCreatable, as before while the logbook
/// switch is off), then the lock. Nothing here reaches the SDK: every refusal comes before it.
/// </summary>
[TestFixture]
public class ControlTemplateTypeLockTests
{
    private BackendConfigurationPnDbContext _db = null!;
    private IEFormCoreService _core = null!;

    [SetUp]
    public void SetUp()
    {
        _db = new BackendConfigurationPnDbContext(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseInMemoryDatabase($"type-lock-{Guid.NewGuid():N}").Options);
        _core = Substitute.For<IEFormCoreService>();
    }

    [TearDown]
    public void TearDown() => _db.Dispose();

    private async Task<int> TemplateAsync()
    {
        var row = new ControlTemplate { CheckListId = 42, Type = ControlTemplateType.ScheduledControl };
        _db.ControlTemplates.Add(row);
        await _db.SaveChangesAsync();
        return row.Id;
    }

    private async Task InSetAsync(int templateId, bool setRemoved = false, bool rowRemoved = false)
    {
        var set = new ControlSet
        {
            Name = "Sæt", WorkflowState = setRemoved ? Constants.WorkflowStates.Removed : Constants.WorkflowStates.Created
        };
        _db.ControlSets.Add(set);
        await _db.SaveChangesAsync();
        _db.ControlSetTemplates.Add(new ControlSetTemplate
        {
            ControlSetId = set.Id, ControlTemplateId = templateId,
            WorkflowState = rowRemoved ? Constants.WorkflowStates.Removed : Constants.WorkflowStates.Created
        });
        await _db.SaveChangesAsync();
    }

    private async Task LinkAsync(int templateId, ControlState state)
    {
        _db.ControlTaskLinks.Add(new ControlTaskLink
        {
            ControlTemplateId = templateId, PropertyId = 1, State = state, WrittenName = "Kontrol",
            WorkflowState = Constants.WorkflowStates.Created
        });
        await _db.SaveChangesAsync();
    }

    private async Task SettingAsync(string name, string value)
    {
        _db.PluginConfigurationValues.Add(new PluginConfigurationValue
        {
            Name = name, Value = value, WorkflowState = Constants.WorkflowStates.Created
        });
        await _db.SaveChangesAsync();
    }

    private Task<bool> LockedAsync(int templateId) =>
        ControlTemplateTypeLock.IsLockedAsync(_db, templateId, CancellationToken.None);

    private ComplianceTemplateService Sut() =>
        new(_db, _core, Substitute.For<IComplianceFormWriter>(), Substitute.For<ITemplateTranslationFiller>());

    private async Task<ComplianceRequestException> SwitchToLogbookAsync(int templateId) =>
        (await Assert.ThrowsAsync<ComplianceRequestException>(() => Sut().UpdateAsync(templateId,
            new ComplianceTemplateModel { Id = templateId, Type = ControlTemplateType.Logbook })))!;

    [Test]
    public async Task Unused_NotLocked()
    {
        var id = await TemplateAsync();

        Assert.That(await LockedAsync(id), Is.False);
    }

    [Test]
    public async Task InALiveSet_Locked()
    {
        var id = await TemplateAsync();
        await InSetAsync(id);

        Assert.That(await LockedAsync(id), Is.True);
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task InARemovedSetOrRow_NotLocked(bool setRemoved, bool rowRemoved)
    {
        var id = await TemplateAsync();
        await InSetAsync(id, setRemoved, rowRemoved);

        Assert.That(await LockedAsync(id), Is.False);
    }

    [TestCase(ControlState.NotStarted, true)]
    [TestCase(ControlState.Running, true)]
    [TestCase(ControlState.Paused, true)]
    [TestCase(ControlState.Closed, false)]
    public async Task BehindAControl_LockedUnlessClosed(ControlState state, bool locked)
    {
        var id = await TemplateAsync();
        await LinkAsync(id, state);

        Assert.That(await LockedAsync(id), Is.EqualTo(locked));
    }

    [Test]
    public async Task SwitchOff_TypeChangeToLogbook_NotCreatableBeforeTheLock()
    {
        var id = await TemplateAsync();
        await InSetAsync(id);
        await SettingAsync(ComplianceModuleSwitch.SettingName, "true");

        var refused = await SwitchToLogbookAsync(id);

        Assert.That((refused.StatusCode, refused.ErrorKeys),
            Is.EqualTo((400, new[] { ComplianceTemplateErrors.TemplateTypeNotCreatable })));
    }

    [Test]
    public async Task SwitchOn_TypeChangeOfATemplateInASet_TypeLocked()
    {
        var id = await TemplateAsync();
        await InSetAsync(id);
        await SettingAsync(ComplianceModuleSwitch.SettingName, "true");
        await SettingAsync(LogbooksSwitch.SettingName, "true");

        var refused = await SwitchToLogbookAsync(id);

        Assert.That((refused.StatusCode, refused.ErrorKeys),
            Is.EqualTo((409, new[] { ComplianceTemplateErrors.TemplateTypeLocked })));
    }

    [Test]
    public async Task SwitchOn_TypeChangeToBoardTask_StillNotCreatable()
    {
        var id = await TemplateAsync();
        await SettingAsync(ComplianceModuleSwitch.SettingName, "true");
        await SettingAsync(LogbooksSwitch.SettingName, "true");

        var refused = (await Assert.ThrowsAsync<ComplianceRequestException>(() => Sut().UpdateAsync(id,
            new ComplianceTemplateModel { Id = id, Type = ControlTemplateType.BoardTask })))!;

        Assert.That(refused.ErrorKeys, Is.EqualTo(new[] { ComplianceTemplateErrors.TemplateTypeNotCreatable }));
    }

    [TestCase(null, "true")]
    [TestCase("false", "true")]
    [TestCase("true", null)]
    [TestCase("true", "nej")]
    public async Task LogbooksSwitch_OnlyWithTheModuleOnAndATrueRow(string? module, string? logbooks)
    {
        if (module != null)
        {
            await SettingAsync(ComplianceModuleSwitch.SettingName, module);
        }

        if (logbooks != null)
        {
            await SettingAsync(LogbooksSwitch.SettingName, logbooks);
        }

        Assert.That(await LogbooksSwitch.IsEnabledAsync(_db), Is.False);
    }

    [Test]
    public async Task LogbooksSwitch_OnWithBoth()
    {
        await SettingAsync(ComplianceModuleSwitch.SettingName, "true");
        await SettingAsync(LogbooksSwitch.SettingName, "true");

        Assert.That(await LogbooksSwitch.IsEnabledAsync(_db), Is.True);
    }
}
