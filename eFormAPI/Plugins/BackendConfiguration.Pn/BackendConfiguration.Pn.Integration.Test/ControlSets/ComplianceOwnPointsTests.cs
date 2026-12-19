#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.ComplianceOwnPoints;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// A property's own points (p3s5), with the module switched on: a hidden second form on one control, its task made
/// when the first own field is saved (following the main control's start, rhythm, group and state), the refusal of
/// a field shown more often than the control, and the locked publisher leaving own points alone. Every test works on
/// a property and templates of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceOwnPointsTests : ComplianceRolloutTestBase
{
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        ComplianceOwnPointsRegistrations.Add(services);
        services.AddSingleton<ILockedTemplateSource, EmbeddedLockedTemplateSource>();
        services.AddTransient<LockedTemplatePublisher>();
    }

    [SetUp]
    public async Task NoOwnPointForms()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlOwnPointForms.ExecuteDeleteAsync();
    }

    private Task<T> OwnAsync<T>(Func<IComplianceOwnPointsService, Task<T>> call) => RequestAsync(call);

    private async Task<(int Property, int Group)> PropertyWithGroupAsync(string name)
    {
        var property = await SeedPropertyAsync(name);
        return (property, await SeedWorkerTagAsync($"Hold {name}", property, SiteId));
    }

    /// <summary>A control of a template with one field (week 1 by default) made by a rollout; returns its main link.</summary>
    private async Task<(int Template, int Property, int Group, int LinkId)> MainControlAsync(string name,
        FieldFrequencyUnit unit = FieldFrequencyUnit.Week, int every = 1)
    {
        var (property, group) = await PropertyWithGroupAsync(name);
        var template = await TemplateAsync(name, new SeedField("Aflæst", unit, every));
        var setId = await SetWithAsync($"Sæt {name}", (template, ControlAppliesTo.Property));
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, group, property));
        var run = await StartRunAsync(rolloutId);
        var result = await RunPropertyAsync(rolloutId, run.RunId, property);
        Assert.That(result.Model.New, Is.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (template, property, group, await db.ControlTaskLinks.Where(x => x.PropertyId == property)
            .Select(x => x.Id).SingleAsync());
    }

    private async Task StartMainAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = await db.ControlTaskLinks.SingleAsync(x => x.Id == linkId);
        var started = await RequestAsync((IBackendConfigurationTaskListService x) => x.SetStatus(
            new TaskListBatchStatusModel { TaskIds = [link.AreaRulePlanningId], Active = true }));
        Assert.That(started.Success, Is.True, started.Message);
        link.State = ControlState.Running;
        await link.Update(db);
    }

    private async Task<int> OwnTemplateAsync(int linkId)
    {
        var made = await OwnAsync(x => x.CreateAsync(linkId));
        Assert.That(made.Success, Is.True, made.Message);
        return made.Model;
    }

    private async Task<bool> SaveOwnFieldAsync(int ownTemplate, FieldFrequencyUnit? unit, int? every)
    {
        var model = (await TemplatesAsync(x => x.GetAsync(ownTemplate))).Model;
        model.Fields = [NewField(new SeedField("Egen måler", unit, every))];
        return (await TemplatesAsync(x => x.UpdateAsync(ownTemplate, model))).Success;
    }

    private static async Task<IReadOnlyList<string>> ErrorKeysOfAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return e.ErrorKeys;
        }

        Assert.Fail("expected a refusal");
        return [];
    }

    [Test]
    public async Task CreateOwnPoints_HiddenFromSkabelonerAndPickers()
    {
        var (template, property, _, linkId) = await MainControlAsync("Skjult");

        var ownId = await OwnTemplateAsync(linkId);

        Assert.That(ownId, Is.Not.EqualTo(template));
        Assert.That(await OwnTemplateAsync(linkId), Is.EqualTo(ownId), "a second call returns the same template");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var row = await db.ControlTemplates.SingleAsync(x => x.Id == ownId);
        var form = await db.ControlOwnPointForms.SingleAsync(x => x.ControlTemplateId == ownId);
        Assert.Multiple(() =>
        {
            Assert.That((row.Type, row.SourceTemplateId, row.ControlFolderId, row.IsLocked),
                Is.EqualTo((ControlTemplateType.ScheduledControl, (int?)template, (int?)null, false)));
            Assert.That(row.CheckListId, Is.GreaterThan(0), "the form is written");
            Assert.That((form.PropertyId, form.ForControlTemplateId, form.LocationKey),
                Is.EqualTo((property, template, 0)));
        });
        Assert.That(await db.ControlOwnPointForms.CountAsync(x => x.PropertyId == property), Is.EqualTo(1));

        var listed = (await TemplatesAsync(x => x.ListAsync(new ComplianceTemplateListRequest()))).Model;
        Assert.That(listed.Select(x => x.Id), Does.Contain(template).And.Not.Contain(ownId));
        Assert.That(await ErrorKeysOfAsync(() => SetsAsync(async x => await x.ReplaceTemplatesAsync(
                await NewSetAsync("Eget sæt"),
                [new ControlSetTemplateModel { ControlTemplateId = ownId, AppliesTo = ControlAppliesTo.Property }]))),
            Is.Not.Empty, "an own-points template is no member of a set");
        Assert.That(await db.ControlSetTemplates.CountAsync(x => x.ControlTemplateId == ownId), Is.Zero);
    }

    [Test]
    public async Task CreateOwnPoints_NotAMainLinkOrMissing_Refused()
    {
        var (_, _, _, linkId) = await MainControlAsync("Afvist");
        Assert.That(await StatusOfAsync(() => OwnAsync(x => x.CreateAsync(0))), Is.EqualTo(404));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == linkId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Part, ControlTaskPart.OwnPoints));
        }

        Assert.That(await StatusOfAsync(() => OwnAsync(x => x.CreateAsync(linkId))), Is.EqualTo(400));
        Assert.That(await CountRowsAsync("ControlOwnPointForms"), Is.Zero);
    }

    [Test]
    public async Task FirstOwnField_CreatesOwnPointsTask_FollowingMainStartRhythmGroupAndState()
    {
        var (template, property, group, linkId) = await MainControlAsync("Følger");
        await StartMainAsync(linkId);
        var ownId = await OwnTemplateAsync(linkId);
        await using (var before = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await before.ControlTaskLinks.CountAsync(x => x.Part == ControlTaskPart.OwnPoints &&
                                                                       x.PropertyId == property), Is.Zero,
                "no task before a field is saved");
        }

        Assert.That(await SaveOwnFieldAsync(ownId, null, null), Is.True);
        Assert.That(await SaveOwnFieldAsync(ownId, null, null), Is.True, "a second save makes no second task");

        await using var db = CreateFreshBackendConfigurationDbContext();
        var main = await db.ControlTaskLinks.SingleAsync(x => x.Id == linkId);
        var own = await db.ControlTaskLinks.SingleAsync(x => x.PropertyId == property &&
                                                              x.Part == ControlTaskPart.OwnPoints);
        var mainTask = await db.AreaRulePlannings.SingleAsync(x => x.Id == main.AreaRulePlanningId);
        var ownTask = await db.AreaRulePlannings.Include(x => x.AreaRule).SingleAsync(x => x.Id == own.AreaRulePlanningId);
        var ownForm = await CheckListOfAsync(ownId);
        Assert.Multiple(async () =>
        {
            Assert.That((own.ControlTemplateId, own.Generation, own.LocationKey, own.ControlRolloutId),
                Is.EqualTo((template, main.Generation, 0, main.ControlRolloutId)));
            Assert.That((own.WrittenRepeatType, own.WrittenRepeatEvery, own.WrittenWorkerTagId),
                Is.EqualTo((main.WrittenRepeatType, main.WrittenRepeatEvery, group)));
            Assert.That(own.State, Is.EqualTo(ControlState.Running));
            Assert.That(own.WrittenCheckListId, Is.EqualTo(ownForm));
            Assert.That(own.WrittenName, Is.EqualTo("Følger – egne punkter"));
            Assert.That(own.PendingChange, Is.Null);
            Assert.That(ownTask.StartDate, Is.EqualTo(mainTask.StartDate));
            Assert.That((ownTask.RepeatType, ownTask.RepeatEvery), Is.EqualTo((mainTask.RepeatType, mainTask.RepeatEvery)));
            Assert.That(ownTask.Status, Is.True, "a running main control: the own points run too");
            Assert.That(ownTask.ComplianceEnabled, Is.True);
            Assert.That(ownTask.AreaRule.EformId, Is.EqualTo(ownForm));
        });
    }

    [Test]
    public async Task FirstOwnField_MainNotStarted_OwnPointsTaskInactive()
    {
        var (_, property, _, linkId) = await MainControlAsync("Ikkestartet");
        var ownId = await OwnTemplateAsync(linkId);

        Assert.That(await SaveOwnFieldAsync(ownId, null, null), Is.True);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var own = await db.ControlTaskLinks.SingleAsync(x => x.PropertyId == property &&
                                                              x.Part == ControlTaskPart.OwnPoints);
        var ownTask = await db.AreaRulePlannings.SingleAsync(x => x.Id == own.AreaRulePlanningId);
        Assert.That((own.State, ownTask.Status), Is.EqualTo((ControlState.NotStarted, false)));
    }

    [Test]
    public async Task OwnField_MoreFrequentThanControl_Refused()
    {
        var (_, property, _, linkId) = await MainControlAsync("Oftere", FieldFrequencyUnit.Month, 1);
        var ownId = await OwnTemplateAsync(linkId);

        var refused = await ErrorKeysOfAsync(() => SaveOwnFieldAsync(ownId, FieldFrequencyUnit.Week, 1));
        Assert.That(refused, Does.Contain(ComplianceOwnPointsErrors.FieldTooFrequent));
        Assert.That(await StatusOfAsync(() => SaveOwnFieldAsync(ownId, FieldFrequencyUnit.Week, 2)), Is.EqualTo(400));
        Assert.That((await TemplatesAsync(x => x.GetAsync(ownId))).Model.Fields, Is.Empty, "nothing was saved");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.ControlTaskLinks.CountAsync(x => x.PropertyId == property &&
                                                                   x.Part == ControlTaskPart.OwnPoints), Is.Zero);
        }

        Assert.That(await SaveOwnFieldAsync(ownId, FieldFrequencyUnit.Month, 3), Is.True, "rarer than the control");
        Assert.That(await SaveOwnFieldAsync(ownId, FieldFrequencyUnit.Month, 1), Is.True, "as often as the control");
        Assert.That(await SaveOwnFieldAsync(ownId, FieldFrequencyUnit.Never, null), Is.True);
        Assert.That(Danish(ComplianceOwnPointsErrors.FieldTooFrequent),
            Is.EqualTo("Feltet kan ikke vises oftere end kontrollen"));
    }

    [Test]
    public async Task FailedOwnPointsCreate_ThenSave_CreatesTask_AndLeavesOneLinkRow()
    {
        var (_, property, _, linkId) = await MainControlAsync("Genforsog");
        var ownId = await OwnTemplateAsync(linkId);

        WizardFails = true;
        Assert.That(await SaveOwnFieldAsync(ownId, null, null), Is.False, "the task could not be made");
        WizardFails = false;
        Assert.That(await SaveOwnFieldAsync(ownId, null, null), Is.True, "the retry makes it");
        Assert.That(await SaveOwnFieldAsync(ownId, null, null), Is.True, "and later saves still work");

        await using var db = CreateFreshBackendConfigurationDbContext();
        var rows = await db.ControlTaskLinks.Where(x => x.PropertyId == property &&
                                                        x.Part == ControlTaskPart.OwnPoints).ToListAsync();
        Assert.That(rows, Has.Count.EqualTo(1), "exactly one own-points link row, removed ones included");
        Assert.That(rows[0].AreaRulePlanningId, Is.GreaterThan(0));
        Assert.That(rows[0].WorkflowState, Is.Not.EqualTo(Constants.WorkflowStates.Removed));
    }

    [Test]
    public async Task OwnTemplate_WithLiveOwnPointsTask_DeleteAndCopyRefused_NothingWritten()
    {
        var (_, _, _, linkId) = await MainControlAsync("Beskyttet");
        var ownId = await OwnTemplateAsync(linkId);
        Assert.That(await SaveOwnFieldAsync(ownId, null, null), Is.True);
        var templatesBefore = await CountRowsAsync("ControlTemplates");

        Assert.That(await StatusOfAsync(() => TemplatesAsync(x => x.DeleteAsync(ownId))), Is.EqualTo(409));
        Assert.That(await StatusOfAsync(() => TemplatesAsync(x => x.CopyAsync(ownId,
            new ComplianceTemplateCopyModel()))), Is.EqualTo(409));

        Assert.That(await CountRowsAsync("ControlTemplates"), Is.EqualTo(templatesBefore), "no copy written");
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That((await db.ControlTemplates.SingleAsync(x => x.Id == ownId)).WorkflowState,
            Is.Not.EqualTo(Constants.WorkflowStates.Removed), "not deleted");
    }

    [Test]
    public async Task LockedUpdate_DoesNotTouchOwnPoints()
    {
        var (_, property, _, linkId) = await MainControlAsync("Låst");
        var ownId = await OwnTemplateAsync(linkId);
        Assert.That(await SaveOwnFieldAsync(ownId, null, null), Is.True);
        async Task<string> SnapshotAsync()
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            var row = await db.ControlTemplates.AsNoTracking().SingleAsync(x => x.Id == ownId);
            var links = await db.ControlTaskLinks.AsNoTracking().Where(x => x.PropertyId == property)
                .OrderBy(x => x.Id).Select(x => $"{x.Id}:{x.UpdatedAt:O}:{x.Version}:{x.WorkflowState}").ToListAsync();
            return $"{row.UpdatedAt:O}|{row.Version}|{row.WorkflowState}|{row.IsLocked}|{row.SourceKey}|" +
                   string.Join(",", links);
        }

        var before = await SnapshotAsync();
        var result = await RequestAsync((LockedTemplatePublisher x) => x.PublishAsync());

        Assert.That(result.Created + result.Updated + result.Revived + result.Skipped, Is.GreaterThan(0),
            "the publisher ran");
        Assert.That(await SnapshotAsync(), Is.EqualTo(before));
        Assert.That((await TemplatesAsync(x => x.GetAsync(ownId))).Model.Fields, Has.Count.EqualTo(1));
    }

    private static string Danish(string key)
    {
        var assembly = typeof(EformBackendConfigurationPlugin).Assembly;
        var name = assembly.GetManifestResourceNames().Single(x => x.EndsWith("localization.json"));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var json = System.Text.Json.JsonDocument.Parse(stream);
        return json.RootElement.EnumerateArray().Single(x => x.GetProperty("Key").GetString() == key)
            .GetProperty("LocalizedValue").GetProperty("da").GetString()!;
    }
}
