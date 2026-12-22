#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Amazon.S3;
using BackendConfiguration.Pn.Grpc.Documents;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Grpc.Core;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Dto;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.eForm.Infrastructure.Constants;

namespace BackendConfiguration.Pn.Services.GrpcServices;

public class DocumentsGrpcService(
    IBackendConfigurationCalendarService calendarService,
    IBackendConfigurationUserPropertyAccess userPropertyAccess,
    IGrpcSiteResolver siteResolver,
    BackendConfigurationPnDbContext dbContext,
    // Part 4b: a control form's SOP (FIELD_PDF). Both null (fixtures that build this class directly) or the
    // compliance module off: FIELD_PDF is an unsupported source, as before 4b.
    IEFormCoreService? coreHelper = null,
    IControlFormFields? controlFormFields = null,
    // Part 4b: logs a switch that cannot be read. Null (fixtures that build this class directly) logs nothing.
    ILogger<DocumentsGrpcService>? logger = null)
    : Documents.DocumentsBase
{
    private const string AttachmentNotFound = "attachment not found";

    /// <summary>Whether the SDK keeps files (its <c>s3Enabled</c> setting); a seam, because the test tenant has none.</summary>
    internal Func<eFormCore.Core, Task<bool>> StorageEnabledAsync { get; init; } = async core =>
        string.Equals(await core.GetSdkSetting(Settings.s3Enabled).ConfigureAwait(false), "true",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a stored file, as the template's SOP download does; a seam, because the test tenant has no bucket.</summary>
    internal Func<eFormCore.Core, string, Task<Stream>> GetFileAsync { get; init; } =
        async (core, fileName) => (await core.GetFileFromS3Storage(fileName).ConfigureAwait(false)).ResponseStream;

    public override async Task<GetAttachmentResponse> GetAttachment(
        GetAttachmentRequest request,
        ServerCallContext context)
    {
        return request.Source switch
        {
            AttachmentSource.CalendarFile => await GetAttachmentCalendarFile(request),
            AttachmentSource.FieldPdf when await ServesFieldPdfAsync(context.CancellationToken) =>
                await GetAttachmentFieldPdf(request, context.CancellationToken),
            _ => throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"Unsupported attachment source: {request.Source}"))
        };
    }

    /// <summary>
    /// FIELD_PDF is served only with both part 4b services and the compliance module on. A switch that cannot be
    /// read answers false: the source is then unsupported, as before 4b.
    /// </summary>
    private async Task<bool> ServesFieldPdfAsync(CancellationToken ct)
    {
        if (coreHelper == null || controlFormFields == null)
        {
            return false;
        }

        try
        {
            return await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger?.LogWarning(e,
                "DocumentsGrpcService.GetAttachment: could not read the compliance module switch; FIELD_PDF answered as unsupported");
            return false;
        }
    }

    /// <summary>The EventId as the AreaRulePlanning id it is per proto contract; otherwise InvalidArgument.</summary>
    private static int ParsePlanningId(GetAttachmentRequest request, string sourceName) =>
        int.TryParse(request.EventId, out var planningId)
            ? planningId
            : throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"EventId must be a valid integer for {sourceName} attachments"));

    private static RpcException AttachmentMissing() => new(new Status(StatusCode.NotFound, AttachmentNotFound));

    /// <summary>
    /// The SOP of a ShowPdf field (<c>Index</c> = the SDK field id) of the control form of the task
    /// (<c>EventId</c> = AreaRulePlanning id): the field must be live and on the form a live ControlTaskLink of the
    /// task last wrote, and that form a control template; otherwise 404. The PDF is the one the field's translation
    /// in the worker's language points at, else any translation's; it is stored as "&lt;hash&gt;.pdf".
    /// </summary>
    private async Task<GetAttachmentResponse> GetAttachmentFieldPdf(GetAttachmentRequest request,
        CancellationToken ct)
    {
        var planningId = ParsePlanningId(request, "FIELD_PDF");
        var sdkSiteId = await EnsurePlanningAccessAsync(planningId);
        var forms = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.AreaRulePlanningId == planningId && x.WorkflowState != Constants.WorkflowStates.Removed &&
                        x.WrittenCheckListId != 0)
            .Select(x => x.WrittenCheckListId)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        if (forms.Count == 0)
        {
            throw AttachmentMissing();
        }

        var core = await coreHelper!.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var fieldId = request.Index;
        var root = await (from field in sdk.Fields.AsNoTracking()
                          join page in sdk.CheckLists on field.CheckListId equals page.Id
                          where field.Id == fieldId && field.WorkflowState != Constants.WorkflowStates.Removed &&
                                field.FieldType.Type == Constants.FieldTypes.ShowPdf
                          select (int?)(page.ParentId ?? page.Id))
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (root == null || !forms.Contains(root.Value) ||
            !await controlFormFields!.IsControlFormAsync(root.Value, ct).ConfigureAwait(false))
        {
            throw AttachmentMissing();
        }

        var languageId = await siteResolver.GetSiteLanguageIdAsync(sdkSiteId).ConfigureAwait(false);
        var rows = await sdk.FieldTranslations.AsNoTracking()
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Constants.WorkflowStates.Removed &&
                        x.DefaultValue != null && x.DefaultValue != "")
            .OrderBy(x => x.Id)
            .Select(x => new { x.LanguageId, x.DefaultValue })
            .ToListAsync(ct).ConfigureAwait(false);
        var hash = (rows.FirstOrDefault(x => x.LanguageId == languageId) ?? rows.FirstOrDefault())?.DefaultValue;
        if (hash == null || !await StorageEnabledAsync(core).ConfigureAwait(false))
        {
            throw AttachmentMissing();
        }

        var storedName = hash + ".pdf";
        var uploaded = await sdk.UploadedDatas.AsNoTracking()
            .Where(x => x.Checksum == hash && x.FileName == storedName &&
                        x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        await using var content = await OpenStoredFileAsync(core, storedName).ConfigureAwait(false);
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, ct).ConfigureAwait(false);
        return new GetAttachmentResponse
        {
            ContentType = "application/pdf",
            Filename = ComplianceTemplateSopService.OriginalFileNameOf(uploaded),
            Data = ByteString.CopyFrom(ms.ToArray())
        };
    }

    /// <summary>A stored file; a hash whose object is not in the bucket (S3's 404) is NotFound "attachment not found".</summary>
    private async Task<Stream> OpenStoredFileAsync(eFormCore.Core core, string storedName)
    {
        try
        {
            return await GetFileAsync(core, storedName).ConfigureAwait(false);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            throw AttachmentMissing();
        }
    }

    /// <summary>
    /// The caller's SDK site, after the checks every attachment of a task makes: the planning exists (404) and the
    /// caller has PropertyWorker access to its property (403).
    /// </summary>
    private async Task<int> EnsurePlanningAccessAsync(int planningId)
    {
        // Get SDK site ID for permission check (same pattern as CalendarGrpcService)
        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync();

        // Permission check: verify user has access to the planning's property
        // (mirrors CalendarGrpcService.GetTasksForWeek permission pattern)
        var planning = await dbContext.AreaRulePlannings
            .Where(x => x.Id == planningId)
            .Select(x => new { x.PropertyId })
            .FirstOrDefaultAsync();

        if (planning == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                "planning not found"));
        }

        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, planning.PropertyId))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to this attachment's property."));
        }

        return sdkSiteId;
    }

    private async Task<GetAttachmentResponse> GetAttachmentCalendarFile(
        GetAttachmentRequest request)
    {
        var planningId = ParsePlanningId(request, "CALENDAR_FILE");

        await EnsurePlanningAccessAsync(planningId);

        // Get the index-th AreaRulePlanningFile for this planning
        // (soft-deleted are filtered, ordered by Id)
        var files = await dbContext.AreaRulePlanningFiles
            .Where(x => x.AreaRulePlanningId == planningId)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.Id)
            .ToListAsync();

        if (request.Index < 0 || request.Index >= files.Count)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                "attachment index out of range"));
        }

        var planningFile = files[request.Index];

        // Delegate to BackendConfigurationCalendarService.DownloadFile to get bytes
        var download = await calendarService.DownloadFile(planningId, planningFile.Id);
        if (download == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                "Failed to download attachment"));
        }

        // Read the stream into bytes for gRPC response
        using var ms = new MemoryStream();
        await download.Content.CopyToAsync(ms);
        var bytes = ms.ToArray();

        return new GetAttachmentResponse
        {
            ContentType = download.MimeType,
            Filename = download.FileName,
            Data = ByteString.CopyFrom(bytes)
        };
    }
}
