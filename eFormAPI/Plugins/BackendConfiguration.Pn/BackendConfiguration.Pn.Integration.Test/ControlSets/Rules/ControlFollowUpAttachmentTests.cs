#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections.Concurrent;
using BackendConfiguration.Pn.Grpc.Documents;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using RpcException = global::Grpc.Core.RpcException;
using StatusCode = global::Grpc.Core.StatusCode;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Part 4b's files in the app with the module on: a control form's SOP is served as GetAttachment(FIELD_PDF)
/// (<c>event_id</c> = the task, <c>index</c> = the ShowPdf field), and UploadPhoto takes a signature sent to a
/// control form's Signature field. Every other request is answered as today.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpAttachmentTests : ControlFollowUpTestBase
{
    /// <summary>The control's fields, in order: two ShowPdf fields, a Signature, a weekly Text and a Picture.</summary>
    private static readonly TemplateFieldSeed[] Shapes =
    [
        new(FieldTypes.ShowPdf, "Vejledning"),
        new(FieldTypes.ShowPdf, "Uden vejledning"),
        new(FieldTypes.Signature, "Underskrift"),
        // Shown every week, so the control is weekly, as SeedControlRoundAsync needs it.
        new(FieldTypes.Text, "Bemærkning", FrequencyUnit: FieldFrequencyUnit.Week, FrequencyEvery: 1),
        new(FieldTypes.Picture, "Foto")
    ];

    private const int Sop = 0, NoSop = 1, Signature = 2, Text = 3, Picture = 4;

    private sealed record Seeded(int PropertyId, DateTime Day, SeededRound Control,
        ConcurrentDictionary<string, byte[]> Stored, string WorkerHash, string OtherHash);

    /// <summary>
    /// A running control of <see cref="Shapes"/> with its round, the module on, and the SOP field's translation in
    /// the worker's language pointing at "Vejledning.pdf" while every other translation points at "Andet sprog.pdf".
    /// </summary>
    private async Task<Seeded> SeedAsync()
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync("SOP-gården");
        var (day, control) = await SeedControlRoundAsync(propertyId, "Hold SOP", Shapes);
        await SwitchOnAsync();

        var (sop, stored) = await SopStoreAsync();
        var templateId = await TemplateOfAsync(await RootOfAsync(control));
        var worker = await sop.UploadAsync(templateId, control.FieldIds[Sop], new MemoryStream(PdfBytes("arbejdersprog")),
            "Vejledning.pdf");
        Assert.That(worker.Success, Is.True, worker.Message);
        var workerHash = (await HashesAsync(control.FieldIds[Sop])).Values.Single();
        var other = await sop.UploadAsync(templateId, control.FieldIds[Sop], new MemoryStream(PdfBytes("andet sprog")),
            "Andet sprog.pdf");
        Assert.That(other.Success, Is.True, other.Message);
        var otherHash = (await HashesAsync(control.FieldIds[Sop])).Values.Single();

        var languageId = await WorkerLanguageAsync();
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var translations = await sdk.FieldTranslations
                .Where(x => x.FieldId == control.FieldIds[Sop] && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync();
            Assert.That(translations.Select(x => x.LanguageId), Does.Contain(languageId),
                "arrange: the field has the worker's language");
            Assert.That(translations, Has.Count.GreaterThan(1), "arrange: and another");
            var own = translations.Single(x => x.LanguageId == languageId);
            own.DefaultValue = workerHash;
            await own.Update(sdk);
        }

        return new Seeded(propertyId, day, control, stored, workerHash, otherHash);
    }

    private async Task<int> WorkerLanguageAsync()
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.Sites.Where(x => x.Id == SiteId).Select(x => x.LanguageId).SingleAsync();
    }

    /// <summary>The non-empty hash of each live translation of the field, by translation id.</summary>
    private async Task<IReadOnlyDictionary<int, string>> HashesAsync(int fieldId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return (await sdk.FieldTranslations.AsNoTracking()
                .Where(x => x.FieldId == fieldId && x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => new { x.Id, x.DefaultValue }).ToListAsync())
            .Where(x => !string.IsNullOrEmpty(x.DefaultValue))
            .GroupBy(x => x.DefaultValue!)
            .ToDictionary(g => g.First().Id, g => g.Key);
    }

    private static Task<GetAttachmentResponse> FieldPdfAsync(DocumentsGrpcService documents, int taskId,
        int fieldId) =>
        documents.GetAttachment(new GetAttachmentRequest
        {
            EventId = InvariantDigits(taskId), Source = AttachmentSource.FieldPdf, Index = fieldId
        }, new AdhocCallContext());

    [Test]
    public async Task GetAttachment_FieldPdf_ServesBytesInWorkerLanguage()
    {
        var seeded = await SeedAsync();
        var documents = await DocumentsSutAsync(SiteId, seeded.Stored);

        var file = await FieldPdfAsync(documents, seeded.Control.TaskId, seeded.Control.FieldIds[Sop]);

        Assert.That((file.ContentType, file.Filename, file.PayloadCase),
            Is.EqualTo(("application/pdf", "Vejledning.pdf", GetAttachmentResponse.PayloadOneofCase.Data)));
        Assert.That(file.Data.ToByteArray(), Is.EqualTo(seeded.Stored[$"{seeded.WorkerHash}.pdf"]));
        Assert.That(file.Data.ToByteArray(), Is.EqualTo(PdfBytes("arbejdersprog")));

        // No PDF in the worker's language: any translation's.
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var languageId = await WorkerLanguageAsync();
            await sdk.FieldTranslations
                .Where(x => x.FieldId == seeded.Control.FieldIds[Sop] && x.LanguageId == languageId)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.DefaultValue, ""));
        }

        var fallback = await FieldPdfAsync(await DocumentsSutAsync(SiteId, seeded.Stored), seeded.Control.TaskId,
            seeded.Control.FieldIds[Sop]);
        Assert.That((fallback.ContentType, fallback.Filename, fallback.Data.ToByteArray()),
            Is.EqualTo(("application/pdf", "Andet sprog.pdf", PdfBytes("andet sprog"))));

        // The calendar file source is untouched: index -1 is still out of range.
        var calendar = await Assert.ThrowsAsync<RpcException>(() => documents.GetAttachment(new GetAttachmentRequest
        {
            EventId = InvariantDigits(seeded.Control.TaskId), Source = AttachmentSource.CalendarFile, Index = -1
        }, new AdhocCallContext()));
        Assert.That((calendar!.StatusCode, calendar.Status.Detail),
            Is.EqualTo((StatusCode.NotFound, "attachment index out of range")));
    }

    [TestCase("NoAccess", StatusCode.PermissionDenied,
        "Caller has no PropertyWorker access to this attachment's property.")]
    [TestCase("NoPlanning", StatusCode.NotFound, "planning not found")]
    [TestCase("TextField", StatusCode.NotFound, "attachment not found")]
    [TestCase("ShowPdfOfAnotherForm", StatusCode.NotFound, "attachment not found")]
    [TestCase("OrdinaryFormShowPdf", StatusCode.NotFound, "attachment not found")]
    [TestCase("LinkToOrdinaryForm", StatusCode.NotFound, "attachment not found")]
    [TestCase("NoSop", StatusCode.NotFound, "attachment not found")]
    [TestCase("NoStorage", StatusCode.NotFound, "attachment not found")]
    [TestCase("ObjectMissingInBucket", StatusCode.NotFound, "attachment not found")]
    [TestCase("SwitchReadFails", StatusCode.InvalidArgument, "Unsupported attachment source: FieldPdf")]
    public async Task GetAttachment_FieldPdf_Refused(string refusal, StatusCode status, string detail)
    {
        var seeded = await SeedAsync();
        var (site, taskId, fieldId) = (SiteId, seeded.Control.TaskId, seeded.Control.FieldIds[Sop]);
        var storage = (IReadOnlyDictionary<string, byte[]>?)seeded.Stored;
        BackendConfigurationPnDbContext? pluginDbContext = null;
        switch (refusal)
        {
            case "NoAccess":
                site = await SeedSiteAsync("Fremmed", await SeedPropertyAsync("Nabogården"));
                break;
            case "NoPlanning":
                taskId = int.MaxValue;
                break;
            case "TextField":
                fieldId = seeded.Control.FieldIds[Text];
                break;
            case "ShowPdfOfAnotherForm":
                var (otherForm, otherFields) = await SeedControlTemplateAsync(new TemplateFieldSeed(
                    FieldTypes.ShowPdf, "Anden vejledning"));
                var (sop, stored) = await SopStoreAsync();
                var uploaded = await sop.UploadAsync(await TemplateOfAsync(otherForm), otherFields[0],
                    new MemoryStream(PdfBytes("anden form")), "Anden.pdf");
                Assert.That(uploaded.Success, Is.True, uploaded.Message);
                storage = stored;
                fieldId = otherFields[0];
                break;
            case "OrdinaryFormShowPdf":
                (taskId, fieldId) = await OrdinaryShowPdfAsync(seeded);
                break;
            case "LinkToOrdinaryForm":
                // The task's link names an ordinary form (no template has it): the form is no control form.
                var (_, ordinaryField) = await OrdinaryShowPdfAsync(seeded);
                await using (var db = CreateFreshBackendConfigurationDbContext())
                {
                    var ordinaryForm = await FormOfFieldAsync(ordinaryField);
                    var linked = await db.ControlTaskLinks
                        .Where(x => x.AreaRulePlanningId == taskId)
                        .ExecuteUpdateAsync(x => x.SetProperty(l => l.WrittenCheckListId, ordinaryForm));
                    Assert.That(linked, Is.EqualTo(1));
                }

                fieldId = ordinaryField;
                break;
            case "NoSop":
                fieldId = seeded.Control.FieldIds[NoSop];
                break;
            case "NoStorage":
                storage = null;
                break;
            case "ObjectMissingInBucket":
                // The field's hash is set, but the bucket has no "<hash>.pdf".
                storage = new Dictionary<string, byte[]>();
                break;
            case "SwitchReadFails":
                // The switch is on, but cannot be read: the source is unsupported, as before 4b.
                pluginDbContext = CreateFreshBackendConfigurationDbContext();
                await pluginDbContext.DisposeAsync();
                break;
        }

        var refused = await Assert.ThrowsAsync<RpcException>(async () =>
            await FieldPdfAsync(await DocumentsSutAsync(site, storage, pluginDbContext), taskId, fieldId));

        Assert.That((refused!.StatusCode, refused.Status.Detail), Is.EqualTo((status, detail)));
    }

    /// <summary>
    /// An ordinary task on the property whose form has a ShowPdf field pointing at a stored SOP: returns the task
    /// and the field.
    /// </summary>
    private async Task<(int TaskId, int FieldId)> OrdinaryShowPdfAsync(Seeded seeded)
    {
        var ordinary = await SeedOrdinaryRoundAsync(seeded.PropertyId, seeded.Day,
            new TemplateFieldSeed(FieldTypes.Text, "Bemærkning"));
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var showPdf = await sdk.FieldTypes.Where(x => x.Type == FieldTypes.ShowPdf).Select(x => x.Id).FirstAsync();
        var field = await sdk.Fields.AsNoTracking().SingleAsync(x => x.Id == ordinary.FieldIds[0]);
        var textField = field.Id;
        field.Id = 0;
        field.FieldTypeId = showPdf;
        field.DisplayIndex += 1;
        await field.Create(sdk);
        foreach (var translation in await sdk.FieldTranslations.AsNoTracking()
                     .Where(x => x.FieldId == textField).ToListAsync())
        {
            translation.Id = 0;
            translation.FieldId = field.Id;
            translation.Text = "Vejledning";
            translation.DefaultValue = seeded.WorkerHash;
            await translation.Create(sdk);
        }

        return (ordinary.TaskId, field.Id);
    }

    private async Task<int> FormOfFieldAsync(int fieldId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await (from f in sdk.Fields
                      join page in sdk.CheckLists on f.CheckListId equals page.Id
                      where f.Id == fieldId
                      select page.ParentId ?? page.Id).SingleAsync();
    }

    // ------------------------------------------------------------------ UploadPhoto

    [Test]
    public async Task UploadPhoto_SignatureFieldId_AcceptedOnControlForm_RefusedOnOrdinaryForm()
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync("Underskriftsgården");
        var (day, control) = await SeedControlRoundAsync(propertyId, "Hold Underskrift", Shapes);
        var ordinary = await SeedOrdinaryRoundAsync(propertyId, day,
            new TemplateFieldSeed(FieldTypes.Signature, "Underskrift"),
            new TemplateFieldSeed(FieldTypes.Picture, "Foto"));
        await SwitchOnAsync();

        // A control form's Signature field takes the signature, as a Picture field takes a photo; each its own slot,
        // as the app takes the next free one, so the photo leaves the signature's upload live.
        await UploadPhotoAsync(control, control.FieldIds[Signature], slot: 0);
        await UploadPhotoAsync(control, control.FieldIds[Picture], slot: 1);
        Assert.That(await UploadedFieldsAsync(control), Is.EquivalentTo(new[]
        {
            control.FieldIds[Signature], control.FieldIds[Picture]
        }));
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var signatureUpload = await (from value in sdk.FieldValues.AsNoTracking()
                                         join upload in sdk.UploadedDatas on value.UploadedDataId equals upload.Id
                                         where value.CaseId == control.CaseId
                                               && value.FieldId == control.FieldIds[Signature]
                                         select upload.WorkflowState).SingleAsync();
            Assert.That(signatureUpload, Is.Not.EqualTo(Constants.WorkflowStates.Removed),
                "the signature's upload is still live");
        }

        // Any other field of the control form is refused as today.
        foreach (var other in new[] { control.FieldIds[Text], control.FieldIds[Sop] })
        {
            var refused = await Assert.ThrowsAsync<RpcException>(() => UploadPhotoAsync(control, other));
            Assert.That((refused!.StatusCode, refused.Status.Detail),
                Is.EqualTo((StatusCode.InvalidArgument, await NotAPictureFieldTextAsync(control, other))));
        }

        // An ordinary form's Signature field is refused as today; its Picture field takes the photo.
        var ordinaryRefused = await Assert.ThrowsAsync<RpcException>(() =>
            UploadPhotoAsync(ordinary, ordinary.FieldIds[0]));
        Assert.That((ordinaryRefused!.StatusCode, ordinaryRefused.Status.Detail),
            Is.EqualTo((StatusCode.InvalidArgument, await NotAPictureFieldTextAsync(ordinary, ordinary.FieldIds[0]))));
        await UploadPhotoAsync(ordinary, ordinary.FieldIds[1]);
        Assert.That(await UploadedFieldsAsync(ordinary), Is.EqualTo(new[] { ordinary.FieldIds[1] }));
    }

    /// <summary>The fields of the round's case that hold an uploaded file.</summary>
    private async Task<IReadOnlyList<int>> UploadedFieldsAsync(SeededRound round)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.FieldValues.AsNoTracking()
            .Where(x => x.CaseId == round.CaseId && x.UploadedDataId != null)
            .Select(x => x.FieldId!.Value).ToListAsync();
    }
}
