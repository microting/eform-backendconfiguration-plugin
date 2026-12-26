#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Grpc.Documents;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using RpcException = global::Grpc.Core.RpcException;
using StatusCode = global::Grpc.Core.StatusCode;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Part 4b's files in the app with the module off (never set, or turned off), with the SDK core and the facts
/// service in place: a calendar file equals Task 0's recording (TestData/RulesBaseline), FIELD_PDF is an
/// unsupported source even for a control form's ShowPdf field with a SOP, and a signature sent to a control form's
/// Signature field is refused with today's text. Checked by <see cref="PartFourTableGuard"/>.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class RulesBaselineAttachmentTests : ControlFollowUpTestBase
{
    private const string Folder = "RulesBaseline";

    /// <summary>A control with a SOP field (with its PDF uploaded) and a Signature field.</summary>
    private static readonly TemplateFieldSeed[] Shapes =
    [
        new(FieldTypes.ShowPdf, "Vejledning"),
        new(FieldTypes.Signature, "Underskrift"),
        // Shown every week, so the control is weekly, as SeedControlRoundAsync needs it.
        new(FieldTypes.Text, "Bemærkning", FrequencyUnit: FieldFrequencyUnit.Week, FrequencyEvery: 1)
    ];

    /// <summary>Task 0's seed plus a control of <see cref="Shapes"/> on the same property, its SOP uploaded.</summary>
    private async Task<(SeededRound Template, SeededRound Sop, IReadOnlyDictionary<string, byte[]> Stored)> SeedAsync()
    {
        var (propertyId, _, template, _) = await SeedRulesBaselineAsync();
        // The rollout needs the module on, as Task 0's seed has it; the switch ends "never set" again below.
        await SwitchOnAsync();
        var (_, sopControl) = await SeedControlRoundAsync(propertyId, "Hold SOP", Shapes);
        var (sop, stored) = await SopStoreAsync();
        var uploaded = await sop.UploadAsync(await TemplateOfAsync(await RootOfAsync(sopControl)),
            sopControl.FieldIds[0], new MemoryStream(PdfBytes("vejledning")), "Vejledning.pdf");
        Assert.That(uploaded.Success, Is.True, uploaded.Message);

        await NeverSwitchedOnAsync();
        return (template, sopControl, stored);
    }

    [Test]
    public async Task GetAttachment_CalendarFile_EqualsRecording_FieldPdfUnsupported()
    {
        var (template, sopControl, stored) = await SeedAsync();
        var taskId = template.TaskId;
        var bytes = Encoding.UTF8.GetBytes("%PDF-1.4\n% Regelkontrol vejledning\n%%EOF\n");
        var uploaded = await RequestAsync((IBackendConfigurationCalendarService x) => x.UploadFile(taskId,
            new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "vejledning.pdf")
            {
                Headers = new HeaderDictionary(), ContentType = "application/pdf"
            }));
        Assert.That(uploaded.Success, Is.True, uploaded.Message);

        foreach (var turnedOff in new[] { false, true })
        {
            if (turnedOff) await SwitchOffAsync();
            var documents = await DocumentsSutAsync(SiteId, stored);
            var file = await documents.GetAttachment(new GetAttachmentRequest
            {
                EventId = InvariantDigits(taskId), Source = AttachmentSource.CalendarFile, Index = 0
            }, new AdhocCallContext());

            await RecordAsync(new JsonObject
            {
                ["ContentType"] = file.ContentType,
                ["Filename"] = file.Filename,
                ["PayloadCase"] = file.PayloadCase.ToString(),
                ["Sha256"] = Convert.ToHexStringLower(SHA256.HashData(file.Data.ToByteArray())),
                ["IndexMinusOne"] = await StatusAsync(documents, taskId, AttachmentSource.CalendarFile, -1),
                ["UnknownSource99"] = await StatusAsync(documents, taskId, (AttachmentSource)99, 0)
            }, Folder, "GetAttachment_CalendarFile");

            // A valid FIELD_PDF request, answered as any unknown source is.
            Assert.That(
                (await StatusAsync(documents, sopControl.TaskId, AttachmentSource.FieldPdf, sopControl.FieldIds[0]))
                .ToJsonString(),
                Is.EqualTo(new JsonObject
                {
                    ["StatusCode"] = nameof(StatusCode.InvalidArgument),
                    ["Detail"] = "Unsupported attachment source: FieldPdf"
                }.ToJsonString()), turnedOff ? "turned off" : "never set");
        }
    }

    [Test]
    public async Task UploadPhoto_SignatureFieldId_RefusedAsToday()
    {
        var (_, sopControl, _) = await SeedAsync();
        var signature = sopControl.FieldIds[1];

        foreach (var turnedOff in new[] { false, true })
        {
            if (turnedOff) await SwitchOffAsync();
            var refused = await Assert.ThrowsAsync<RpcException>(() => UploadPhotoAsync(sopControl, signature));
            Assert.That((refused!.StatusCode, refused.Status.Detail),
                Is.EqualTo((StatusCode.InvalidArgument, await NotAPictureFieldTextAsync(sopControl, signature))),
                turnedOff ? "turned off" : "never set");
        }

        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        Assert.That(await sdk.FieldValues.AnyAsync(x => x.CaseId == sopControl.CaseId && x.UploadedDataId != null),
            Is.False,
            "nothing attached");
    }

    private static async Task<JsonNode> StatusAsync(DocumentsGrpcService service, int taskId,
        AttachmentSource source, int index)
    {
        try
        {
            await service.GetAttachment(new GetAttachmentRequest
            {
                EventId = InvariantDigits(taskId), Source = source, Index = index
            }, new AdhocCallContext());
        }
        catch (RpcException e)
        {
            return new JsonObject { ["StatusCode"] = e.StatusCode.ToString(), ["Detail"] = e.Status.Detail };
        }

        return "answered";
    }
}
