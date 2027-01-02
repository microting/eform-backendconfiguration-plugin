#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Grpc.Logbook;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ControlRules;
using global::Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// LB-G5: a logbook entry's free photos ("Tilføj kommentar eller billede"), sent with field_id 0 and free. Each is an
/// SDK ExtraFieldValue "picture" of the entry's case on the form's page; it shares the entry's photo cap, counts as a
/// photo for the rules, rides along on a follow-up and shows on Status and in the report.
/// </summary>
public partial class ControlFollowUpLogbookTests
{
    /// <summary>2026-09-21 15:13:20 UTC: a past device time, within the accepted range.</summary>
    private const long FreePhotoTs = 1_790_000_000 + 3600;

    private Task<UploadEntryPhotoResponse> UploadFreeAsync(string key, string requestId, int fieldId = 0,
        bool free = true) =>
        EntriesAsync(x =>
        {
            x.PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask;
            return x.UploadPhotoAsync(SiteId, new UploadEntryPhotoMeta
            {
                EntryKey = key, FieldId = fieldId, Free = free, ContentType = "image/png", RequestId = requestId,
                ClientTsUnix = FreePhotoTs
            }, new MemoryStream(Png));
        });

    private async Task<List<Microting.eForm.Infrastructure.Data.Entities.ExtraFieldValue>> ExtrasAsync(int caseId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.ExtraFieldValues.AsNoTracking().Where(x => x.CaseId == caseId).OrderBy(x => x.Id)
            .ToListAsync();
    }

    [Test]
    public async Task FreePhoto_StoredAsAPictureExtraOnTheFormsPage_AndTheSdkCaseReadShowsIt()
    {
        var (_, key) = await OpenEntryAsync("Frit foto");
        var entry = await EntryAsync(key);

        var photo = await UploadFreeAsync(key, "f1");

        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var sdkCase = await sdk.Cases.AsNoTracking().SingleAsync(x => x.Id == entry.MicrotingSdkCaseId);
        var page = await sdk.CheckLists.AsNoTracking().SingleAsync(x => x.ParentId == entry.CheckListId);
        var pictureTypeId = await sdk.FieldTypes.AsNoTracking().Where(x => x.Type == FieldTypes.Picture)
            .Select(x => x.Id).SingleAsync();
        var extra = (await ExtrasAsync(sdkCase.Id)).Single();
        var at = DateTimeOffset.FromUnixTimeSeconds(FreePhotoTs).UtcDateTime;
        Assert.Multiple(() =>
        {
            Assert.That(photo.Replayed, Is.False);
            Assert.That(extra.UploadedDataId.ToString(), Is.EqualTo(photo.StorageId));
            Assert.That(extra.FieldType, Is.EqualTo("picture"));
            Assert.That(extra.FieldTypeId, Is.EqualTo(pictureTypeId));
            Assert.That(extra.CheckListId, Is.EqualTo(page.Id), "on the page, where the SDK shows the extras");
            Assert.That(extra.WorkerId, Is.EqualTo(sdkCase.WorkerId));
            Assert.That(extra.DoneAt, Is.EqualTo(at));
            Assert.That(extra.Date, Is.EqualTo(at));
            Assert.That(page.ExtraFieldsEnabled, Is.EqualTo((short)1));
        });
        Assert.That(await PhotoRowsAsync(sdkCase.Id), Is.Zero, "no field value row");

        var core = await SdkAsync();
        var danish = await sdk.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        var reply = await core.CaseRead(sdkCase.Id, danish);
        var pictures = reply.ElementList.OfType<CheckListValue>().SelectMany(x => x.ExtraPictures).ToList();
        Assert.That(pictures.Select(x => x.UploadedDataObj.Id.ToString()), Is.EqualTo(new[] { photo.StorageId }));
    }

    [Test]
    public async Task FreePhoto_WithAFieldId_OrFieldIdZeroWithoutFree_InvalidArgument_NothingStored()
    {
        var (logbook, key) = await OpenEntryAsync("Forkert frit foto");
        var entry = await EntryAsync(key);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var uploads = await sdk.UploadedDatas.CountAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(await StatusAsync(() => UploadFreeAsync(key, "a", fieldId: logbook.FieldIds[PictureField])),
                Is.EqualTo(StatusCode.InvalidArgument), "a free photo names no field");
            Assert.That(await StatusAsync(() => UploadFreeAsync(key, "b", free: false)),
                Is.EqualTo(StatusCode.InvalidArgument), "field_id 0 is only a free photo");
        });
        Assert.That(await sdk.UploadedDatas.CountAsync(), Is.EqualTo(uploads));
        Assert.That(await ExtrasAsync(entry.MicrotingSdkCaseId), Is.Empty);
        await using var fresh = (await SdkAsync()).DbContextHelper.GetDbContext();
        Assert.That(await fresh.CheckLists.AsNoTracking().Where(x => x.ParentId == entry.CheckListId)
            .Select(x => x.ExtraFieldsEnabled).SingleAsync(), Is.Not.EqualTo((short)1), "the page is untouched");
    }

    [Test]
    public async Task FreePhoto_Replayed_AndSharesTheCapWithTheFieldPhotos()
    {
        var (logbook, key) = await OpenEntryAsync("Frie fotos loft");
        var entry = await EntryAsync(key);
        var first = await UploadFreeAsync(key, "f0");
        for (var i = 1; i < LogbookEntrySteps.MaxPhotosPerEntry; i++)
        {
            await UploadAsync(SiteId, key, logbook.FieldIds[PictureField], $"r{i}");
        }

        var replay = await UploadFreeAsync(key, "f0");
        Assert.Multiple(async () =>
        {
            Assert.That((replay.Replayed, replay.StorageId), Is.EqualTo((true, first.StorageId)));
            Assert.That(await StatusAsync(() => UploadFreeAsync(key, "one-too-many")),
                Is.EqualTo(StatusCode.ResourceExhausted), "the free photo counts against the cap");
            Assert.That(await StatusAsync(() => UploadAsync(SiteId, key, logbook.FieldIds[PictureField], "field-too-many")),
                Is.EqualTo(StatusCode.ResourceExhausted));
        });
        Assert.That(await ExtrasAsync(entry.MicrotingSdkCaseId), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task FreePhoto_AfterSubmit_FailedPrecondition()
    {
        var (_, key) = await OpenEntryAsync("Frit foto sent");
        await SubmitAsync(SiteId, key);

        Assert.That(await StatusAsync(() => UploadFreeAsync(key, "late")), Is.EqualTo(StatusCode.FailedPrecondition));
        Assert.That(await ExtrasAsync((await EntryAsync(key)).MicrotingSdkCaseId), Is.Empty);
    }

    [Test]
    public async Task FreePhoto_CountsAsThePhotoOfARequirePhotoRule_AndRidesAlongOnTheFollowUp()
    {
        var logbook = await LogbookAsync("Frit fotokrav", _propertyId);
        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "9")));
        var photo = await UploadFreeAsync(key, "f1");
        await SubmitAsync(SiteId, key);

        var entry = await EntryAsync(key);
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlRuleHits.Where(x => x.LogbookEntryId == entry.Id &&
                                                        x.Action == FieldRuleAction.RequirePhoto)
            .Select(x => x.EvidenceMissing).SingleAsync(), Is.False);

        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var custom = await sdk.Cases.AsNoTracking().Where(x => x.Id == entry.MicrotingSdkCaseId).Select(x => x.Custom)
            .SingleAsync();
        var uploadId = int.Parse(photo.StorageId);
        var upload = await sdk.UploadedDatas.AsNoTracking().SingleAsync(x => x.Id == uploadId);
        Assert.Multiple(async () =>
        {
            Assert.That((await ControlCaseEvidence.FollowUpPhotosAsync(sdk, entry.MicrotingSdkCaseId, custom, null,
                withLogbookFreePhotos: true)).Select(x => x.FileName), Is.EqualTo(new[] { upload.FileName }));
            Assert.That(await ControlCaseEvidence.FollowUpPhotosAsync(sdk, entry.MicrotingSdkCaseId, custom, null),
                Is.Empty, "a control round's read never looks at the extras");
        });
    }

    [Test]
    public async Task FreePhoto_OnStatus_AndInTheReport()
    {
        var logbook = await LogbookAsync("Skadedyr", _propertyId);
        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3", "Se billedet")));
        var photo = await UploadFreeAsync(key, "f1");
        await SubmitAsync(SiteId, key);
        var without = await SubmittedEntryAsync(logbook, _propertyId, "3");
        var entry = await EntryAsync(key);

        var rows = (await StatusReaderAsync(x => x.EntriesAsync(logbook.TemplateId, Yesterday, Tomorrow, null))).Model;
        var withPhoto = rows.Single(x => x.EntryId == entry.Id);
        Assert.Multiple(() =>
        {
            Assert.That(withPhoto.Comment, Is.EqualTo("Se billedet"));
            Assert.That(withPhoto.Photos.Select(x => x.UploadedDataId.ToString()), Is.EqualTo(new[] { photo.StorageId }));
            Assert.That(withPhoto.Photos.Single().FileName, Does.StartWith($"{photo.StorageId}_700_"));
            Assert.That(withPhoto.Photos.Single().ThumbnailFileName, Does.StartWith($"{photo.StorageId}_300_"));
            Assert.That(rows.Single(x => x.EntryId == without.Id).Photos, Is.Empty);
        });

        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var danish = await sdk.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        var data = await RequestAsync((IServiceProvider sp) => ReportService(sp, new FakeControlReportPdfConverter())
            .ReadAsync(logbook.TemplateId, entry.CheckListId, "Skadedyr", _propertyId, danish, Yesterday, Tomorrow,
                default));
        var reported = data.Entries.Single(x => x.EntryId == entry.Id);
        Assert.Multiple(() =>
        {
            Assert.That(reported.Images.Select(x => x.UploadedDataId.ToString()), Is.EqualTo(new[] { photo.StorageId }));
            Assert.That(reported.ImageNo, Is.Not.Null, "the entry has a photo appendix block");
            Assert.That(data.Entries.Single(x => x.EntryId == without.Id).ImageNo, Is.Null);
        });
    }

    [Test]
    public async Task GetServerInfo_LogbookFreePhotos_RightAfterLogbooks_OnlyWithTheSwitch()
    {
        var on = (await (await EventsSutAsync(SiteId)).GetServerInfo(new GetServerInfoRequest(),
            new AdhocCallContext())).Capabilities.ToList();
        Assert.That(on.IndexOf("logbook_free_photos"), Is.EqualTo(on.IndexOf("logbooks") + 1));

        await LogbooksAsync(false);
        try
        {
            var off = await (await EventsSutAsync(SiteId)).GetServerInfo(new GetServerInfoRequest(),
                new AdhocCallContext());
            Assert.That(off.Capabilities, Does.Not.Contain("logbook_free_photos"));
        }
        finally
        {
            await LogbooksAsync(true);
        }
    }
}
