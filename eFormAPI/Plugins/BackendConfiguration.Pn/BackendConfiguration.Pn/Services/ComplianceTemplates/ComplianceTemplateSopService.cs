#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Dto;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <inheritdoc />
/// <remarks>
/// Stored as the host's visual editor stores a ShowPdf file (EFormVisualEditorService): a temp file, its MD5 hash
/// from <c>PdfUpload</c>, the file put to storage as "&lt;hash&gt;.pdf", an <see cref="UploadedData"/> row, and the hash
/// in <c>DefaultValue</c> of the field's translations, where the SDK reads a ShowPdf field's file. The SDK's
/// <see cref="UploadedData"/> has no column for the name a file was uploaded with, so it is kept in
/// <c>OriginalFileLocation</c> (<see cref="OriginalFileNameOf"/>). A tenant without S3 cannot keep the file
/// (<c>PutFileToStorageSystem</c> stores nothing there), so an upload is refused before anything is written.
/// </remarks>
public sealed class ComplianceTemplateSopService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper) : IComplianceTemplateSopService
{
    /// <summary>The largest PDF accepted: 20 MB.</summary>
    public const long MaxBytes = 20L * 1024 * 1024;

    /// <summary>The download name when the uploaded name is unknown.</summary>
    private const string DefaultFileName = "SOP.pdf";

    private const string Removed = Constants.WorkflowStates.Removed;
    private const string PdfExtension = ".pdf";
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();

    /// <summary>Puts a local file to the SDK's storage; a seam, because the test tenant has no bucket.</summary>
    internal Func<eFormCore.Core, string, string, Task> PutFileAsync { get; init; } =
        (core, localPath, fileName) => core.PutFileToStorageSystem(localPath, fileName);

    /// <summary>Whether the SDK keeps files (its <c>s3Enabled</c> setting reads "true"); a seam, as the two below.</summary>
    internal Func<eFormCore.Core, Task<bool>> StorageEnabledAsync { get; init; } = async core =>
        string.Equals(await core.GetSdkSetting(Settings.s3Enabled).ConfigureAwait(false), "true",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a stored file; a seam, because the test tenant has no bucket.</summary>
    internal Func<eFormCore.Core, string, Task<Stream>> GetFileAsync { get; init; } =
        async (core, fileName) => (await core.GetFileFromS3Storage(fileName).ConfigureAwait(false)).ResponseStream;

    public async Task<OperationDataResult<ComplianceSopModel>> UploadAsync(int templateId, int fieldId, Stream pdf,
        string fileName, CancellationToken ct = default)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var checkListId = await ShowPdfFieldAsync(sdk, templateId, fieldId, ct).ConfigureAwait(false);
        if (!await StorageEnabledAsync(core).ConfigureAwait(false))
        {
            throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.SopStorageUnavailable);
        }

        var folder = Path.Combine(Path.GetTempPath(), "templates", "fields-pdf-files",
            checkListId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        var localPath = Path.Combine(folder, $"{Guid.NewGuid():N}{PdfExtension}");
        try
        {
            await CopyPdfAsync(pdf, localPath, ct).ConfigureAwait(false);
            var hash = await core.PdfUpload(localPath).ConfigureAwait(false)
                       ?? throw new InvalidOperationException($"Uploading the SOP of field {fieldId} failed");
            var storedName = hash + PdfExtension;
            await PutFileAsync(core, localPath, storedName).ConfigureAwait(false);

            var uploaded = new UploadedData
            {
                Checksum = hash, FileName = storedName, Extension = PdfExtension,
                OriginalFileLocation = OriginalName(fileName)
            };
            await uploaded.Create(sdk).ConfigureAwait(false);
            await WriteHashAsync(sdk, fieldId, hash, ct).ConfigureAwait(false);
            return new OperationDataResult<ComplianceSopModel>(true, ToModel(uploaded));
        }
        finally
        {
            File.Delete(localPath);
        }
    }

    public async Task<ComplianceSopFile> DownloadAsync(int templateId, int fieldId, CancellationToken ct = default)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        await ShowPdfFieldAsync(sdk, templateId, fieldId, ct).ConfigureAwait(false);
        var hash = (await HashesAsync(sdk, [fieldId], ct).ConfigureAwait(false)).GetValueOrDefault(fieldId)
                   ?? throw ComplianceRequestException.NotFound(ComplianceTemplateErrors.SopNotFound);
        var uploaded = (await UploadsAsync(sdk, [hash], ct).ConfigureAwait(false)).GetValueOrDefault(hash);
        var content = await GetFileAsync(core, hash + PdfExtension).ConfigureAwait(false);
        return new ComplianceSopFile(content, NameOf(uploaded));
    }

    public async Task<OperationResult> DeleteAsync(int templateId, int fieldId, CancellationToken ct = default)
    {
        await using var sdk = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        await ShowPdfFieldAsync(sdk, templateId, fieldId, ct).ConfigureAwait(false);
        await WriteHashAsync(sdk, fieldId, null, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// The name a SOP was uploaded with (see the remarks of the class), or "SOP.pdf" (also without an upload row). Internal: the app's FIELD_PDF
    /// download (Task 5) names its file with it.
    /// </summary>
    internal static string OriginalFileNameOf(UploadedData? uploaded) => NameOf(uploaded);

    /// <summary>The uploaded name; "SOP.pdf" when it is unknown or there is no upload row.</summary>
    private static string NameOf(UploadedData? uploaded) =>
        string.IsNullOrWhiteSpace(uploaded?.OriginalFileLocation) ? DefaultFileName : uploaded.OriginalFileLocation;

    /// <summary>
    /// The SOP of each of the ShowPdf fields <paramref name="fieldIds"/> that has one; no query for an empty list.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<int, ComplianceSopModel>> SopsAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> fieldIds, CancellationToken ct)
    {
        if (fieldIds.Count == 0)
        {
            return new Dictionary<int, ComplianceSopModel>();
        }

        var hashes = await HashesAsync(sdk, fieldIds, ct).ConfigureAwait(false);
        var uploads = await UploadsAsync(sdk, hashes.Values.Distinct().ToList(), ct).ConfigureAwait(false);
        return hashes.ToDictionary(x => x.Key, x => ToModel(uploads.GetValueOrDefault(x.Value)));
    }

    private static ComplianceSopModel ToModel(UploadedData? uploaded) =>
        new() { FileName = NameOf(uploaded), UploadedAt = uploaded?.CreatedAt };

    /// <summary>The hash a field points at: the first live translation with one (one PDF serves every language).</summary>
    private static async Task<Dictionary<int, string>> HashesAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> fieldIds, CancellationToken ct) =>
        (await sdk.FieldTranslations.AsNoTracking()
            .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Removed && x.DefaultValue != null &&
                        x.DefaultValue != "")
            .OrderBy(x => x.Id)
            .Select(x => new { x.FieldId, x.DefaultValue })
            .ToListAsync(ct).ConfigureAwait(false))
        .GroupBy(x => x.FieldId)
        .ToDictionary(g => g.Key, g => g.First().DefaultValue);

    /// <summary>The latest live upload row of each hash, as this service writes them ("&lt;hash&gt;.pdf").</summary>
    private static async Task<Dictionary<string, UploadedData>> UploadsAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<string> hashes, CancellationToken ct)
    {
        var names = hashes.Select(x => x + PdfExtension).ToList();
        return (await sdk.UploadedDatas.AsNoTracking()
                .Where(x => hashes.Contains(x.Checksum) && names.Contains(x.FileName) && x.WorkflowState != Removed)
                .OrderByDescending(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.Checksum)
            .ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>Writes the hash (null: none) to every live translation of the field that holds another value.</summary>
    private static async Task WriteHashAsync(MicrotingDbContext sdk, int fieldId, string? hash, CancellationToken ct)
    {
        var translations = await sdk.FieldTranslations
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var translation in translations.Where(x => x.DefaultValue != hash))
        {
            translation.DefaultValue = hash;
            await translation.Update(sdk).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The form of the template when <paramref name="fieldId"/> is a live ShowPdf field on its page and the template
    /// is live and not locked; otherwise 404.
    /// </summary>
    private async Task<int> ShowPdfFieldAsync(MicrotingDbContext sdk, int templateId, int fieldId,
        CancellationToken ct)
    {
        var checkListId = await dbContext.ControlTemplates.AsNoTracking()
                              .Where(x => x.Id == templateId && x.WorkflowState != Removed && x.CheckListId != 0 &&
                                          !x.IsLocked)
                              .Select(x => (int?)x.CheckListId)
                              .FirstOrDefaultAsync(ct).ConfigureAwait(false)
                          ?? throw ComplianceRequestException.NotFound(ComplianceTemplateErrors.TemplateNotFound);
        var isShowPdf = await sdk.Fields.AsNoTracking()
            .AnyAsync(x => x.Id == fieldId && x.WorkflowState != Removed && x.ParentFieldId == null &&
                           sdk.CheckLists.Any(page => page.Id == x.CheckListId && page.ParentId == checkListId &&
                                                      page.WorkflowState != Removed) &&
                           sdk.FieldTypes.Any(t => t.Id == x.FieldTypeId && t.Type == Constants.FieldTypes.ShowPdf),
                ct).ConfigureAwait(false);
        return isShowPdf
            ? checkListId
            : throw ComplianceRequestException.NotFound(ComplianceTemplateErrors.FieldNotFound);
    }

    /// <summary>Copies at most <see cref="MaxBytes"/> to the file; a larger or non-PDF upload is 400.</summary>
    private static async Task CopyPdfAsync(Stream pdf, string localPath, CancellationToken ct)
    {
        await using var file = new FileStream(localPath, FileMode.Create, FileAccess.Write);
        var buffer = new byte[81920];
        var head = new byte[PdfMagic.Length];
        var headFilled = 0;
        long total = 0;
        int read;
        while ((read = await pdf.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxBytes)
            {
                throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.SopNotPdf);
            }

            var take = Math.Min(read, head.Length - headFilled);
            buffer.AsSpan(0, take).CopyTo(head.AsSpan(headFilled));
            headFilled += take;
            await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        if (headFilled < head.Length || !head.AsSpan().SequenceEqual(PdfMagic))
        {
            throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.SopNotPdf);
        }
    }

    private static string OriginalName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/')).Trim();
        return string.IsNullOrEmpty(name) ? DefaultFileName : name;
    }
}
