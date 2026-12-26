#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// 6c, Adhoc on shared areas (spec §3, §7; R4): the switch-on run links Adhoc areas to top-level areas, the Adhoc
/// picker reads LiveAndOpen, Adhoc's own create/rename/delete on a twin go through the shared tree, "Områder" ticks and
/// unticks Adhoc with its twin, and a control's follow-up takes the control's area. Off is lossless.
/// </summary>
[TestFixture]
public class SharedAreasAdhocTests : SharedAreasTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private SharedAreasSwitchService Switch(BackendConfigurationPnDbContext db)
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(7);
        return new SharedAreasSwitchService(db, [new AdhocSwitchStep(db)], user);
    }

    private static SharedLocationService Areas(BackendConfigurationPnDbContext db) =>
        new(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), null);

    private static async Task<TException> RefusedAsync<TException>(System.Func<Task> call)
        where TException : System.Exception
    {
        try
        {
            await call();
        }
        catch (TException e)
        {
            return e;
        }

        Assert.Fail($"expected {typeof(TException).Name}");
        throw new System.InvalidOperationException();
    }

    private async Task<int> AdhocAreaAsync(int propertyId, string name)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new AdhocArea { PropertyId = propertyId, Name = name };
        await area.Create(db);
        return area.Id;
    }

    private async Task<int> LocationAsync(int propertyId, string name, PropertyLocationKind kind,
        int? parentId = null, bool closed = false, params LocationModule[] modules)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = kind, Name = name, SortOrder = 1,
            ClosedAt = closed ? System.DateTime.UtcNow : null
        };
        await area.Create(db);
        foreach (var module in modules)
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        return area.Id;
    }

    private async Task<List<(int AdhocAreaId, int AreaId)>> LinksAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.AdhocAreaPlaces.AsNoTracking().Where(x => x.WorkflowState != Removed)
                .Join(db.PropertyLocations.Where(p => p.PropertyId == propertyId), l => l.PropertyLocationId,
                    p => p.Id, (l, _) => new { l.AdhocAreaId, l.PropertyLocationId })
                .ToListAsync())
            .Select(x => (x.AdhocAreaId, x.PropertyLocationId)).ToList();
    }

    private async Task<SharedAreasSwitchModel> SetSwitchAsync(bool on)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await Switch(db).SetAsync(on);
    }

    private async Task<List<LocationModule>> LiveModulesAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocationModules.AsNoTracking()
            .Where(x => x.PropertyLocationId == areaId && x.WorkflowState != Removed)
            .Select(x => x.Module).OrderBy(x => x).ToListAsync();
    }

    private async Task<int> FollowUpTaskOnAsync(int propertyId, int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var task = await AdhocTestKit.CreateSut(db).CreateFollowUp(new AdhocFollowUpCreateModel
        {
            SourceRef = "6c-" + areaId, PropertyId = propertyId, Title = "Rist løs", PropertyLocationId = areaId
        });
        return task.AreaId!.Value;
    }

    [Test]
    public async Task SwitchOn_LinksSameNameOpenArea_CreatesTheRest_AndRecordsTheRun()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, null);
        var property = await SeedPropertyAsync("Linkgården");
        var vaskeplads = await AdhocAreaAsync(property, "Vaskeplads");
        var vaerksted = await AdhocAreaAsync(property, "Værksted");
        var lukket = await AdhocAreaAsync(property, "Lade");
        var stald = await LocationAsync(property, " vaskeplads ", PropertyLocationKind.Outdoor);
        await LocationAsync(property, "Lade", PropertyLocationKind.Stable, closed: true);

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var preview = await Switch(db).PreviewAsync();
            var mine = preview.Properties.Single(x => x.PropertyId == property);
            Assert.That((mine.Linked, mine.Created), Is.EqualTo((1, 2)));
        }

        var result = await SetSwitchAsync(true);
        Assert.That(result.Enabled, Is.True);
        Assert.That(result.LastRun, Is.Not.Null);
        Assert.That(result.LastRun!.FinishedAt, Is.Not.Null);
        Assert.That(result.LastRun.Failed, Is.Zero, result.LastRun.ErrorText);

        var links = await LinksAsync(property);
        Assert.That(links.Select(x => x.AdhocAreaId), Is.EquivalentTo(new[] { vaskeplads, vaerksted, lukket }));
        Assert.That(links.Single(x => x.AdhocAreaId == vaskeplads).AreaId, Is.EqualTo(stald));
        Assert.That(await LiveModulesAsync(stald), Is.EqualTo(new[] { LocationModule.Adhoc }));

        await using var read = CreateFreshBackendConfigurationDbContext();
        var made = await read.PropertyLocations.AsNoTracking()
            .Where(x => links.Select(l => l.AreaId).Contains(x.Id) && x.Id != stald).ToListAsync();
        Assert.That(made.Select(x => x.Name), Is.EquivalentTo(new[] { "Værksted", "Lade (2)" }));
        Assert.That(made.All(x => x.Kind == PropertyLocationKind.Room && x.ParentId == null), Is.True);
        var names = await read.AdhocAreas.AsNoTracking().Where(x => x.PropertyId == property)
            .Select(x => x.Name).ToListAsync();
        Assert.That(names, Is.EquivalentTo(new[] { "Vaskeplads", "Værksted", "Lade" }), "Adhoc areas keep their names");
    }

    [Test]
    public async Task SwitchOn_Twice_LinksNothingNew_AndOffIsLossless()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, null);
        var property = await SeedPropertyAsync("Gentaggården");
        await AdhocAreaAsync(property, "Foderlade");
        await SetSwitchAsync(true);
        var first = await LinksAsync(property);

        var off = await SetSwitchAsync(false);
        Assert.That(off.Enabled, Is.False);
        Assert.That(await LinksAsync(property), Is.EquivalentTo(first), "off keeps the links");

        await SetSwitchAsync(true);
        Assert.That(await LinksAsync(property), Is.EquivalentTo(first), "a rerun links nothing new");
        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That(await read.PropertyLocations.CountAsync(x => x.PropertyId == property && x.Name == "Foderlade"),
            Is.EqualTo(1));
    }

    [Test]
    public async Task Picker_ListsTwinsOfOpenAreasByPath_AndHidesClosed()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Plukkegården");
        var stald = await LocationAsync(property, "Stald 1", PropertyLocationKind.Stable, null, false,
            LocationModule.Adhoc);
        var rum = await LocationAsync(property, "Rum A", PropertyLocationKind.Room, stald, false, LocationModule.Adhoc);
        var lukket = await LocationAsync(property, "Gammel", PropertyLocationKind.Room, null, true,
            LocationModule.Adhoc);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            foreach (var id in new[] { stald, rum, lukket })
            {
                await AdhocTwins.EnsureTwinAsync(db, await db.PropertyLocations.SingleAsync(x => x.Id == id));
            }
        }

        await using var read = CreateFreshBackendConfigurationDbContext();
        var list = await AdhocTestKit.CreateSut(read).ListAreas(AdhocTestKit.Owner(), property);
        Assert.That(list.Select(x => x.Name), Is.EqualTo(new[] { "Stald 1", "Stald 1 › Rum A" }));
    }

    [Test]
    public async Task AdhocCreate_WithSwitchOn_MakesSharedAreas_AndSkipsDuplicates()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Opretgården");
        var udendoers = await LocationAsync(property, "Gylletank", PropertyLocationKind.Outdoor);

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await AdhocTestKit.CreateSut(db).CreateAreas(AdhocTestKit.Owner(), property,
                ["Gylletank", "Kontor", "kontor", " "]);
        }

        Assert.That(await LiveModulesAsync(udendoers), Is.EqualTo(new[] { LocationModule.Adhoc }));
        var links = await LinksAsync(property);
        Assert.That(links, Has.Count.EqualTo(2));
        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That(await read.PropertyLocations.CountAsync(x => x.PropertyId == property && x.Name == "Kontor"),
            Is.EqualTo(1));
    }

    [Test]
    public async Task AdhocRenameAndDelete_OnATwin_GoThroughTheSharedArea()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Omdøbgården");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await AdhocTestKit.CreateSut(db).CreateAreas(AdhocTestKit.Owner(), property, ["Mødelokale"]);
        }

        var (twin, area) = (await LinksAsync(property)).Single();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await AdhocTestKit.CreateSut(db).RenameArea(AdhocTestKit.Owner(), twin, "Frokoststue");
        }

        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That((await read.PropertyLocations.SingleAsync(x => x.Id == area)).Name, Is.EqualTo("Frokoststue"));
            Assert.That((await read.AdhocAreas.SingleAsync(x => x.Id == twin)).Name, Is.EqualTo("Frokoststue"));
        }

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await AdhocTestKit.CreateSut(db).DeleteArea(AdhocTestKit.Owner(), twin);
        }

        Assert.That(await LiveModulesAsync(area), Is.Empty, "the area leaves Adhoc");
        Assert.That(await LinksAsync(property), Is.Empty);
    }

    [Test]
    public async Task AdhocRename_OfAnAreaOtherModulesUse_IsRefused()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Fællesgården");
        var area = await LocationAsync(property, "Stald 2", PropertyLocationKind.Stable, null, false,
            LocationModule.Compliance, LocationModule.Adhoc);
        int twin;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            twin = await AdhocTwins.EnsureTwinAsync(db, await db.PropertyLocations.SingleAsync(x => x.Id == area));
        }

        await using var call = CreateFreshBackendConfigurationDbContext();
        var e = await RefusedAsync<System.ArgumentException>(() =>
            AdhocTestKit.CreateSut(call).RenameArea(AdhocTestKit.Owner(), twin, "Stald 3"));
        Assert.That(e.Message, Does.Contain("Compliance (ny) › Områder"));
    }

    [Test]
    public async Task Omraader_TickAdhoc_MakesTwin_UntickRefusedWhileTasks()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Tikgården");
        var area = await LocationAsync(property, "Maskinhus", PropertyLocationKind.Stable, null, false,
            LocationModule.Compliance);

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var result = await Areas(db).SetModulesAsync(area, new SharedLocationModulesModel
            {
                Modules = [LocationModule.Compliance, LocationModule.Adhoc]
            });
            Assert.That(result.Success, Is.True, result.Message);
        }

        var link = (await LinksAsync(property)).Single();
        Assert.That(link.AreaId, Is.EqualTo(area));
        var twinOfTask = await FollowUpTaskOnAsync(property, area);
        Assert.That(twinOfTask, Is.EqualTo(link.AdhocAreaId), "the follow-up lands on the area's twin");

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var e = await RefusedAsync<ComplianceRequestException>(() => Areas(db).SetModulesAsync(area,
                new SharedLocationModulesModel { Modules = [LocationModule.Compliance] }));
            Assert.That(e.ErrorKeys, Does.Contain(SharedLocationErrors.ModuleInUse));
        }

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var e = await RefusedAsync<ComplianceRequestException>(() => Areas(db).DeleteAsync(area, false));
            Assert.That(e.ErrorKeys, Does.Contain(SharedLocationErrors.LiveAdhocTasks));
        }
    }

    [Test]
    public async Task Omraader_Rename_RenamesTheTwin()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Navngården");
        var area = await LocationAsync(property, "Laden", PropertyLocationKind.Stable, null, false,
            LocationModule.Adhoc);
        int twin;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            twin = await AdhocTwins.EnsureTwinAsync(db, await db.PropertyLocations.SingleAsync(x => x.Id == area));
        }

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var result = await Areas(db).UpdateAsync(area, new PropertyLocationUpdateModel
            {
                ParentId = null, Name = "Den gamle lade", SortOrder = 1
            });
            Assert.That(result.Success, Is.True, result.Message);
        }

        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That((await read.AdhocAreas.SingleAsync(x => x.Id == twin)).Name, Is.EqualTo("Den gamle lade"));
    }

    [Test]
    public async Task FollowUp_OnAChildArea_TicksAdhocUpward()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Opadgården");
        var stald = await LocationAsync(property, "Stald 4", PropertyLocationKind.Stable, null, false,
            LocationModule.Compliance);
        var sti = await LocationAsync(property, "Sti 1", PropertyLocationKind.Room, stald, false,
            LocationModule.Compliance);

        var twin = await FollowUpTaskOnAsync(property, sti);

        Assert.That(await LiveModulesAsync(stald), Does.Contain(LocationModule.Adhoc));
        Assert.That(await LiveModulesAsync(sti), Does.Contain(LocationModule.Adhoc));
        var links = await LinksAsync(property);
        Assert.That(links.Select(x => x.AreaId), Is.EquivalentTo(new[] { stald, sti }));
        Assert.That(links.Single(x => x.AreaId == sti).AdhocAreaId, Is.EqualTo(twin));
    }

    [Test]
    public async Task FollowUp_WithSwitchOff_UsesTheAdhocAreaOfTheName()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "false");
        var property = await SeedPropertyAsync("Navnefølgegården");
        var adhoc = await AdhocAreaAsync(property, "Stald 5");
        var area = await LocationAsync(property, "stald 5", PropertyLocationKind.Stable, null, false,
            LocationModule.Compliance);
        var other = await LocationAsync(property, "Kalvehus", PropertyLocationKind.Stable, null, false,
            LocationModule.Compliance);

        Assert.That(await FollowUpTaskOnAsync(property, area), Is.EqualTo(adhoc));
        var made = await FollowUpTaskOnAsync(property, other);
        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That((await read.AdhocAreas.SingleAsync(x => x.Id == made)).Name, Is.EqualTo("Kalvehus"));
        Assert.That(await LinksAsync(property), Is.Empty, "no link while the switch is off");
        Assert.That(await LiveModulesAsync(area), Is.EqualTo(new[] { LocationModule.Compliance }));
    }

    [Test]
    public async Task FollowUp_OnAClosedArea_IsRefused()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Lukketgården");
        var area = await LocationAsync(property, "Gammel stald", PropertyLocationKind.Stable, null, true,
            LocationModule.Compliance);
        await using var db = CreateFreshBackendConfigurationDbContext();
        await RefusedAsync<System.ArgumentException>(() => AdhocTestKit.CreateSut(db).CreateFollowUp(
            new AdhocFollowUpCreateModel
            {
                SourceRef = "6c-closed", PropertyId = property, Title = "x", PropertyLocationId = area
            }));
    }

    [Test]
    public async Task Status_WithSwitchOff_LeavesTheAreaAsItWas_AndTheTwinStaysLinked()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var property = await SeedPropertyAsync("Slukgården");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await AdhocTestKit.CreateSut(db).CreateAreas(AdhocTestKit.Owner(), property, ["Kælder"]);
        }

        var (twin, area) = (await LinksAsync(property)).Single();
        await SetSwitchAsync(false);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            // Off: Adhoc's own rename is today's, on the Adhoc area alone.
            await AdhocTestKit.CreateSut(db).RenameArea(AdhocTestKit.Owner(), twin, "Kælder 2");
        }

        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That((await read.PropertyLocations.SingleAsync(x => x.Id == area)).Name, Is.EqualTo("Kælder"));
        Assert.That(await LinksAsync(property), Has.Count.EqualTo(1));
        Assert.That(await read.AdhocTasks.CountAsync(x => x.AreaId == twin && x.WorkflowState != Removed), Is.Zero);
    }
}
