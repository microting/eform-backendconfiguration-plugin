#nullable enable
// The folder is Rules/, the namespace is part 3's (NewTableGuard), and the class name starts with ControlFollowUp
// (PartFourTableGuard): a submitted entry writes ControlRuleHits.
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Grpc.Logbook;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Google.Protobuf;
using global::Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NSubstitute;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;
using EntryState = Microting.EformBackendConfigurationBase.Infrastructure.Const.LogbookEntryState;
using LogbookEntryRow = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.LogbookEntry;

/// <summary>
/// Roadmap L3 (phase 10c): Program's placements and the app's logbook entries, with the module and the logbook switch
/// on (the switch row is seeded in this fixture only). The logbook "Skadedyr" has a Number "Fælder" (max 8: above
/// asks for a photo and makes a follow-up in 3 days), a CheckBox "Spor" and a Picture "Foto".
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public partial class ControlFollowUpLogbookTests : ControlFollowUpTestBase
{
    private const int NumberField = 0;
    private const int CheckBoxField = 1;
    private const int PictureField = 2;

    /// <summary>A 1×1 PNG.</summary>
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly TemplateFieldSeed[] Fields =
    [
        new(FieldTypes.Number, "Fælder", Max: "8",
            Rules:
            [
                new ComplianceFieldRuleModel { Condition = FieldRuleCondition.AboveMax, Action = FieldRuleAction.RequirePhoto },
                new ComplianceFieldRuleModel
                    { Condition = FieldRuleCondition.AboveMax, Action = FieldRuleAction.CreateFollowUp, ActionValue = "3" }
            ]),
        new(FieldTypes.CheckBox, "Spor"),
        new(FieldTypes.Picture, "Foto")
    ];

    private int _propertyId;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        // The real PropertyWorkers gate (the base's substitute knows one property only).
        services.AddTransient<IBackendConfigurationUserPropertyAccess, BackendConfigurationUserPropertyAccess>();
        services.AddTransient<ILogbookWorkerAccess, LogbookWorkerAccess>();
        services.AddTransient<ILogbookPlacementService, LogbookPlacementService>();
        services.AddTransient<LogbookEntryService>();
    }

    [SetUp]
    public async Task LogbooksOn()
    {
        await SwitchOnAsync();
        await LogbooksAsync(true);
        _propertyId = await SeedPropertyAsync($"Logbogsgården {Guid.NewGuid():N}"[..24]);
    }

    private async Task LogbooksAsync(bool on)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await AdhocTestKit.SetSettingAsync(db, LogbooksSwitch.SettingName, on ? "true" : null);
    }

    // ------------------------------------------------------------------ helpers

    private sealed record Logbook(int TemplateId, IReadOnlyList<int> FieldIds);

    /// <summary>A Logbook of <see cref="Fields"/> written through the template service, placed on the properties.</summary>
    private async Task<Logbook> LogbookAsync(string name, params int[] propertyIds)
    {
        var created = await TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = name, Type = ControlTemplateType.Logbook
        }));
        Assert.That(created.Success, Is.True, created.Message);
        var model = (await TemplatesAsync(x => x.GetAsync(created.Model))).Model;
        model.Fields = Fields.Select(seed => new ComplianceFieldModel
        {
            FieldType = seed.FieldType, Required = seed.Required,
            Texts = [new ComplianceFieldTextModel { LanguageId = DanishLanguageId, Label = seed.Label }],
            MinValue = seed.Min, MaxValue = seed.Max, Rules = (seed.Rules ?? []).ToList()
        }).ToList();
        var saved = await TemplatesAsync(x => x.UpdateAsync(model.Id, model));
        Assert.That(saved.Success, Is.True, saved.Message);
        var fieldIds = (await TemplatesAsync(x => x.GetAsync(created.Model))).Model.Fields
            .OrderBy(x => x.DisplayIndex).Select(x => x.FieldId!.Value).ToList();
        if (propertyIds.Length > 0)
        {
            await PlaceAsync(created.Model, propertyIds);
        }

        return new Logbook(created.Model, fieldIds);
    }

    private async Task PlaceAsync(int templateId, params int[] propertyIds)
    {
        var placed = await PlacementsAsync(x => x.SetPlacementsAsync(templateId, propertyIds));
        Assert.That(placed.Success, Is.True, placed.Message);
    }

    private Task<T> PlacementsAsync<T>(Func<ILogbookPlacementService, Task<T>> call) => RequestAsync(call);

    private Task<T> EntriesAsync<T>(Func<LogbookEntryService, Task<T>> call) => RequestAsync(call);

    private static CreateLogbookEntryRequest Create(string key, int propertyId, Logbook logbook, string number,
        string comment = "") => new()
    {
        EntryKey = key,
        PropertyId = propertyId.ToString(),
        LogbookId = logbook.TemplateId.ToString(),
        LogbookEtag = "etag",
        Comment = comment,
        ClientTsUnix = 1_790_000_000, // 2026-09-21: a past device time, within the accepted range
        FieldValues =
        {
            new FieldValueWrite { FieldId = logbook.FieldIds[NumberField], Value = number },
            new FieldValueWrite { FieldId = logbook.FieldIds[CheckBoxField], Value = "true" }
        }
    };

    private Task<UploadEntryPhotoResponse> UploadAsync(int siteId, string key, int fieldId, string requestId) =>
        EntriesAsync(x =>
        {
            x.PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask;
            return x.UploadPhotoAsync(siteId, new UploadEntryPhotoMeta
            {
                EntryKey = key, FieldId = fieldId, ContentType = "image/png", RequestId = requestId
            }, new MemoryStream(Png));
        });

    private Task<LogbookEntryResponse> SubmitAsync(int siteId, string key) =>
        EntriesAsync(x => x.SubmitAsync(siteId, new SubmitLogbookEntryRequest { EntryKey = key }));

    private static async Task<StatusCode> StatusAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (RpcException e)
        {
            return e.StatusCode;
        }

        return StatusCode.OK;
    }

    private async Task<LogbookEntryRow> EntryAsync(string key)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.LogbookEntries.AsNoTracking().SingleAsync(x => x.ClientKey == key);
    }

    private static string Key() => Guid.NewGuid().ToString();

    /// <summary>The rows an entry must never write: compliances, tasks, plannings, planning cases and folders.</summary>
    private async Task<int[]> PlanningRowCountsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return
        [
            await db.Compliances.CountAsync(), await db.AreaRulePlannings.CountAsync(), await ip.Plannings.CountAsync(),
            await ip.PlanningCases.CountAsync(), await ip.PlanningCaseSites.CountAsync(), await sdk.Folders.CountAsync()
        ];
    }

    // ------------------------------------------------------------------ placements

    [Test]
    public async Task Placements_Put_RevivesRemovesAndIsAllOrNothing()
    {
        var second = await SeedPropertyAsync("Anden gård");
        var logbook = await LogbookAsync("Skadedyr");

        await PlaceAsync(logbook.TemplateId, _propertyId, second);
        await PlaceAsync(logbook.TemplateId, _propertyId);
        await PlaceAsync(logbook.TemplateId, _propertyId, second);

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var rows = await db.LogbookPlacements.Where(x => x.ControlTemplateId == logbook.TemplateId).ToListAsync();
            Assert.That(rows, Has.Count.EqualTo(2), "a removed placement is revived, not added again");
            Assert.That(rows.Select(x => x.WorkflowState), Is.All.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(rows.Single(x => x.PropertyId == second).Version, Is.EqualTo(3), "created, removed, revived");
        }

        var refused = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
            PlacementsAsync(x => x.SetPlacementsAsync(logbook.TemplateId, [_propertyId, 99_999_999])))!;
        Assert.That(refused.ErrorKeys, Is.EqualTo(new[] { LogbookErrors.PropertyUnknown }));

        var list = (await PlacementsAsync(x => x.GetPlacementsAsync(logbook.TemplateId))).Model;
        Assert.That(list.Where(x => x.Placed).Select(x => x.PropertyId), Is.EquivalentTo(new[] { _propertyId, second }),
            "nothing written by the refused call");
        var listed = (await PlacementsAsync(x => x.ListAsync())).Model.Single(x => x.TemplateId == logbook.TemplateId);
        Assert.That(listed.PropertyCount, Is.EqualTo(2));
    }

    [Test]
    public async Task Placements_OfScheduledControlOrRemovedTemplate_404()
    {
        var control = await TemplateAsync("Planlagt", new SeedField("Felt"));
        var logbook = await LogbookAsync("Fjernet");
        await TemplatesAsync(x => x.DeleteAsync(logbook.TemplateId));

        foreach (var id in new[] { control, logbook.TemplateId })
        {
            var get = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
                PlacementsAsync(x => x.GetPlacementsAsync(id)))!;
            var put = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
                PlacementsAsync(x => x.SetPlacementsAsync(id, [_propertyId])))!;
            Assert.That(new[] { get.StatusCode, put.StatusCode }, Is.All.EqualTo(404));
        }
    }

    [Test]
    public async Task Delete_AndTypeSwitch_RefusedWhilePlacedOrWithEntries()
    {
        var logbook = await LogbookAsync("Låst", _propertyId);
        Assert.That((await TemplatesAsync(x => x.GetAsync(logbook.TemplateId))).Model.TypeLocked, Is.True);

        var delete = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
            TemplatesAsync(x => x.DeleteAsync(logbook.TemplateId)))!;
        Assert.That(delete.ErrorKeys, Is.EqualTo(new[] { ComplianceControlSetErrors.TemplateInUse }));

        var model = (await TemplatesAsync(x => x.GetAsync(logbook.TemplateId))).Model;
        model.Type = ControlTemplateType.ScheduledControl;
        var switched = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
            TemplatesAsync(x => x.UpdateAsync(logbook.TemplateId, model)))!;
        Assert.That(switched.ErrorKeys, Is.EqualTo(new[] { ComplianceTemplateErrors.TemplateTypeLocked }));

        // Unplaced, but an entry stays: still in use.
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(Key(), _propertyId, logbook, "1")));
        await PlaceAsync(logbook.TemplateId);
        var stillUsed = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
            TemplatesAsync(x => x.DeleteAsync(logbook.TemplateId)))!;
        Assert.That(stillUsed.ErrorKeys, Is.EqualTo(new[] { ComplianceControlSetErrors.TemplateInUse }));
    }

    // ------------------------------------------------------------------ ListLogbooks

    [Test]
    public async Task ListLogbooks_OnlyPlacedLiveLogbooks_WithRules()
    {
        var placed = await LogbookAsync("Placeret", _propertyId);
        await LogbookAsync("Ikke placeret");
        var removed = await LogbookAsync("Fjernet igen", _propertyId);
        await PlaceAsync(removed.TemplateId);
        var other = await SeedPropertyAsync("Uden logbøger");

        var list = await EntriesAsync(x => x.ListAsync(SiteId, DanishLanguageId, _propertyId.ToString()));

        var logbook = list.Logbooks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(logbook.Id, Is.EqualTo(placed.TemplateId.ToString()));
            Assert.That(logbook.Name, Is.EqualTo("Placeret"));
            Assert.That(logbook.Etag, Has.Length.EqualTo(16));
            Assert.That(logbook.Fields.Select(f => f.Id), Is.EqualTo(placed.FieldIds));
            Assert.That(logbook.Fields[NumberField].Control, Is.True, "the field_rules extensions");
            Assert.That(logbook.Fields[NumberField].Rules, Has.Count.EqualTo(2));
            Assert.That(logbook.Fields[NumberField].MaxValue, Is.EqualTo("8"));
        });
        var again = await EntriesAsync(x => x.ListAsync(SiteId, DanishLanguageId, _propertyId.ToString()));
        Assert.That(again.Logbooks.Single().Etag, Is.EqualTo(logbook.Etag), "stable while nothing changes");
        Assert.That((await EntriesAsync(x => x.ListAsync(SiteId, DanishLanguageId, other.ToString()))).Logbooks,
            Is.Empty, "a new property starts with none");
    }

    // ------------------------------------------------------------------ entries

    [Test]
    public async Task CreateUploadSubmit_OneLocalCaseWithoutFolder_Status100_NoPlanningRows()
    {
        var logbook = await LogbookAsync("Skadedyr", _propertyId);
        var before = await PlanningRowCountsAsync();
        var key = Key();

        var created = await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3", "Alt ok")));
        var photo = await UploadAsync(SiteId, key, logbook.FieldIds[PictureField], "r1");
        var submitted = await SubmitAsync(SiteId, key);

        var entry = await EntryAsync(key);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var sdkCase = await sdk.Cases.AsNoTracking().SingleAsync(x => x.Id == entry.MicrotingSdkCaseId);
        var values = await sdk.FieldValues.AsNoTracking().Where(x => x.CaseId == sdkCase.Id).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(created.State, Is.EqualTo(Grpc.Logbook.LogbookEntryState.Open));
            Assert.That(created.Replayed, Is.False);
            Assert.That(submitted.State, Is.EqualTo(Grpc.Logbook.LogbookEntryState.Submitted));
            Assert.That(submitted.EntryId, Is.EqualTo(entry.Id.ToString()));
            Assert.That(entry.State, Is.EqualTo(EntryState.Submitted));
            Assert.That(entry.SubmittedAt, Is.Not.Null);
            Assert.That(entry.CheckListId, Is.EqualTo(sdkCase.CheckListId));
            Assert.That(sdkCase.Status, Is.EqualTo(100));
            Assert.That(sdkCase.FolderId, Is.Null, "no folder");
            Assert.That(sdkCase.SiteId, Is.EqualTo(SiteId));
            Assert.That(values.Single(v => v.FieldId == logbook.FieldIds[NumberField]).Value, Is.EqualTo("3"));
            Assert.That(values.Single(v => v.FieldId == logbook.FieldIds[CheckBoxField]).Value, Is.EqualTo("checked"));
            Assert.That(values.Where(v => v.UploadedDataId != null).Select(v => v.UploadedDataId.ToString()),
                Is.EqualTo(new[] { photo.StorageId }));
            Assert.That(EventsGrpcServiceComment(sdkCase.Custom), Is.EqualTo("Alt ok"));
        });
        Assert.That(await PlanningRowCountsAsync(), Is.EqualTo(before),
            "no Compliance, AreaRulePlanning, ItemPlanning, PlanningCase(Site) or folder");
    }

    private static string? EventsGrpcServiceComment(string custom) =>
        BackendConfiguration.Pn.Services.GrpcServices.EventsGrpcService.CommentTextOf(custom);

    [Test]
    public async Task EveryRpc_Replayed_WritesNothing()
    {
        var logbook = await LogbookAsync("Gentag", _propertyId);
        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3")));
        var first = await UploadAsync(SiteId, key, logbook.FieldIds[PictureField], "r1");
        var entry = await EntryAsync(key);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var valueRows = await sdk.FieldValues.CountAsync(x => x.CaseId == entry.MicrotingSdkCaseId);

        var create = await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3")));
        var upload = await UploadAsync(SiteId, key, logbook.FieldIds[PictureField], "r1");
        await SubmitAsync(SiteId, key);
        var submit = await SubmitAsync(SiteId, key);

        Assert.Multiple(() =>
        {
            Assert.That(create.Replayed, Is.True);
            Assert.That(upload.Replayed, Is.True);
            Assert.That(upload.StorageId, Is.EqualTo(first.StorageId));
            Assert.That(submit.Replayed, Is.True);
        });
        Assert.That(await sdk.FieldValues.CountAsync(x => x.CaseId == entry.MicrotingSdkCaseId), Is.EqualTo(valueRows));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.LogbookEntries.CountAsync(x => x.ClientKey == key), Is.EqualTo(1));
    }

    [Test]
    public async Task Create_FieldNotInCurrentForm_FailedPrecondition()
    {
        var logbook = await LogbookAsync("Ændret", _propertyId);
        var request = Create(Key(), _propertyId, logbook, "3");
        request.FieldValues.Add(new FieldValueWrite { FieldId = 99_999_999, Value = "x" });

        Assert.That(await StatusAsync(() => EntriesAsync(x => x.CreateAsync(SiteId, request))),
            Is.EqualTo(StatusCode.FailedPrecondition));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.LogbookEntries.AnyAsync(x => x.ClientKey == request.EntryKey), Is.False);
    }

    [Test]
    public async Task OtherWorkersKey_AlreadyExistsOnCreate_NotFoundOnUploadAndSubmit()
    {
        var logbook = await LogbookAsync("Delt", _propertyId);
        var otherLogbook = await LogbookAsync("Anden", _propertyId);
        var other = await SeedSiteAsync("Anden medarbejder", _propertyId);
        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3")));

        Assert.Multiple(async () =>
        {
            Assert.That(await StatusAsync(() => EntriesAsync(x => x.CreateAsync(other,
                Create(key, _propertyId, logbook, "3")))), Is.EqualTo(StatusCode.AlreadyExists));
            Assert.That(await StatusAsync(() => UploadAsync(other, key, logbook.FieldIds[PictureField], "r")),
                Is.EqualTo(StatusCode.NotFound));
            Assert.That(await StatusAsync(() => SubmitAsync(other, key)), Is.EqualTo(StatusCode.NotFound));
            Assert.That(await StatusAsync(() => EntriesAsync(x => x.CreateAsync(SiteId,
                Create(key, _propertyId, otherLogbook, "3")))), Is.EqualTo(StatusCode.AlreadyExists),
                "the same site's key for another logbook");
        });
    }

    [Test]
    public async Task Submit_BeforeTheCaseExists_FailedPrecondition()
    {
        var logbook = await LogbookAsync("Halvvejs", _propertyId);
        var key = Key();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new LogbookEntryRow
            {
                ClientKey = key, ControlTemplateId = logbook.TemplateId, PropertyId = _propertyId, SdkSiteId = SiteId,
                State = EntryState.Open
            }.Create(db);
        }

        Assert.That(await StatusAsync(() => SubmitAsync(SiteId, key)), Is.EqualTo(StatusCode.FailedPrecondition));

        // A retry of the create resumes at the case.
        var resumed = await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3")));
        Assert.That(resumed.Replayed, Is.False);
        Assert.That((await EntryAsync(key)).MicrotingSdkCaseId, Is.GreaterThan(0));
        Assert.That((await SubmitAsync(SiteId, key)).State, Is.EqualTo(Grpc.Logbook.LogbookEntryState.Submitted));
    }

    [Test]
    public async Task NoPropertyWorker_PermissionDenied()
    {
        var logbook = await LogbookAsync("Lukket", _propertyId);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.PropertyWorkers.Where(x => x.PropertyId == _propertyId && x.WorkerId == SiteId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        Assert.Multiple(async () =>
        {
            Assert.That(await StatusAsync(() => EntriesAsync(x => x.ListAsync(SiteId, null, _propertyId.ToString()))),
                Is.EqualTo(StatusCode.PermissionDenied));
            Assert.That(await StatusAsync(() => EntriesAsync(x => x.CreateAsync(SiteId,
                Create(Key(), _propertyId, logbook, "3")))), Is.EqualTo(StatusCode.PermissionDenied));
        });
    }

    /// <summary>The M6 hook: every RPC asks <see cref="ILogbookWorkerAccess"/>, and a refusal there refuses it.</summary>
    [Test]
    public async Task EveryRpc_GoesThroughTheWorkerAccessHook()
    {
        var logbook = await LogbookAsync("Krog", _propertyId);
        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3")));
        var hook = Substitute.For<ILogbookWorkerAccess>();
        hook.CanUseAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(false);

        async Task<StatusCode> Denied(Func<LogbookEntryService, Task> call) => await StatusAsync(() =>
            RequestAsync(async (IServiceProvider sp) =>
            {
                var sut = ActivatorUtilities.CreateInstance<LogbookEntryService>(sp, hook);
                sut.PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask;
                await call(sut);
                return true;
            }));

        Assert.Multiple(async () =>
        {
            Assert.That(await Denied(x => x.ListAsync(SiteId, null, _propertyId.ToString())),
                Is.EqualTo(StatusCode.PermissionDenied));
            Assert.That(await Denied(x => x.CreateAsync(SiteId, Create(Key(), _propertyId, logbook, "3"))),
                Is.EqualTo(StatusCode.PermissionDenied));
            Assert.That(await Denied(x => x.UploadPhotoAsync(SiteId, new UploadEntryPhotoMeta
                {
                    EntryKey = key, FieldId = logbook.FieldIds[PictureField], ContentType = "image/png"
                }, new MemoryStream(Png))), Is.EqualTo(StatusCode.PermissionDenied));
            Assert.That(await Denied(x => x.SubmitAsync(SiteId, new SubmitLogbookEntryRequest { EntryKey = key })),
                Is.EqualTo(StatusCode.PermissionDenied));
        });
        await hook.Received(4).CanUseAsync(SiteId, _propertyId, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task SwitchOff_Unimplemented_AndNoCapability()
    {
        var logbook = await LogbookAsync("Slukket", _propertyId);
        var on = await (await EventsSutAsync(SiteId)).GetServerInfo(new GetServerInfoRequest(), new AdhocCallContext());
        Assert.That(on.Capabilities, Does.Contain("logbooks"));
        Assert.That(on.Capabilities.ToList().IndexOf("logbooks"),
            Is.EqualTo(on.Capabilities.ToList().IndexOf("field_rules") + 1), "right after field_rules");

        await LogbooksAsync(false);
        try
        {
            var off = await (await EventsSutAsync(SiteId)).GetServerInfo(new GetServerInfoRequest(),
                new AdhocCallContext());
            Assert.That(off.Capabilities, Does.Not.Contain("logbooks"));
            var key = Key();
            Assert.Multiple(async () =>
            {
                Assert.That(await StatusAsync(() => EntriesAsync(x => x.ListAsync(SiteId, null, _propertyId.ToString()))),
                    Is.EqualTo(StatusCode.Unimplemented));
                Assert.That(await StatusAsync(() => EntriesAsync(x => x.CreateAsync(SiteId,
                    Create(key, _propertyId, logbook, "3")))), Is.EqualTo(StatusCode.Unimplemented));
                Assert.That(await StatusAsync(() => UploadAsync(SiteId, key, logbook.FieldIds[PictureField], "r")),
                    Is.EqualTo(StatusCode.Unimplemented));
                Assert.That(await StatusAsync(() => SubmitAsync(SiteId, key)), Is.EqualTo(StatusCode.Unimplemented));
            });
        }
        finally
        {
            await LogbooksAsync(true);
        }
    }

    // ------------------------------------------------------------------ rules

    [Test]
    public async Task Submit_RequirePhoto_WithAndWithoutThePhoto()
    {
        var logbook = await LogbookAsync("Fotokrav", _propertyId);
        var without = Key();
        var with = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(without, _propertyId, logbook, "9")));
        await SubmitAsync(SiteId, without);
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(with, _propertyId, logbook, "9")));
        await UploadAsync(SiteId, with, logbook.FieldIds[PictureField], "r1");
        await SubmitAsync(SiteId, with);

        await using var db = CreateFreshBackendConfigurationDbContext();
        async Task<bool> EvidenceMissing(string key)
        {
            var entry = await EntryAsync(key);
            return await db.ControlRuleHits.Where(x => x.LogbookEntryId == entry.Id &&
                                                       x.Action == FieldRuleAction.RequirePhoto)
                .Select(x => x.EvidenceMissing).SingleAsync();
        }

        Assert.That(await EvidenceMissing(without), Is.True);
        Assert.That(await EvidenceMissing(with), Is.False);
    }

    [Test]
    public async Task Submit_CreateFollowUp_MakesOneAdhocTask_AndTheControlReadersIgnoreIt()
    {
        var logbook = await LogbookAsync("Opfølgning", _propertyId);
        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "9")));
        var calls = FollowUpCalls;

        await SubmitAsync(SiteId, key);
        await SubmitAsync(SiteId, key);

        var entry = await EntryAsync(key);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var hit = await db.ControlRuleHits.AsNoTracking()
            .SingleAsync(x => x.LogbookEntryId == entry.Id && x.Action == FieldRuleAction.CreateFollowUp);
        Assert.Multiple(() =>
        {
            Assert.That(FollowUpCalls - calls, Is.EqualTo(1), "one follow-up, also on a repeated submit");
            Assert.That(hit.AdhocTaskId, Is.Not.Null);
            Assert.That((hit.ControlTaskLinkId, hit.ComplianceId, hit.PropertyId), Is.EqualTo((0, 0, _propertyId)));
            Assert.That(hit.MicrotingSdkCaseId, Is.EqualTo(entry.MicrotingSdkCaseId));
            Assert.That(hit.Source, Is.EqualTo(ControlHitSource.App));
        });
        var task = await db.AdhocTasks.AsNoTracking().SingleAsync(x => x.Id == hit.AdhocTaskId);
        Assert.That(task.SourceRef, Is.EqualTo($"lbk:{entry.Id}:{hit.FieldId}:{hit.FieldRuleId}"));
        Assert.That(task.Title, Does.StartWith("Opfølgning"));

        // The control path of the consequences never reads a logbook hit, even by its case.
        await db.ControlRuleHits.Where(x => x.Id == hit.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AdhocTaskId, (int?)null));
        calls = FollowUpCalls;
        await RequestAsync(async (IControlRuleConsequences x) =>
        {
            await x.FinishAsync(entry.MicrotingSdkCaseId);
            return true;
        });
        Assert.That(FollowUpCalls, Is.EqualTo(calls));
    }
}
