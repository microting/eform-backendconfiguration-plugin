#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceReport;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// LB-G5: the free photos of a logbook entry ("Tilføj kommentar eller billede"), photos that belong to no field. Each
/// is an SDK <see cref="ExtraFieldValue"/> of the entry's case on the form's page, the row the SDK case read and its
/// PDF already show once the page has <c>ExtraFieldsEnabled</c>. Only a logbook entry writes one.
/// </summary>
internal static class LogbookFreePhotos
{
    /// <summary>The <see cref="ExtraFieldValue.FieldType"/> of a photo, as the SDK's case read matches it.</summary>
    internal const string PictureType = "picture";

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The live free photo rows of the cases, each with an upload.</summary>
    internal static IQueryable<ExtraFieldValue> Live(MicrotingDbContext sdk, IReadOnlyCollection<int> caseIds) =>
        sdk.ExtraFieldValues.AsNoTracking()
            .Where(x => x.CaseId != null && caseIds.Contains(x.CaseId.Value) && x.WorkflowState != Removed
                        && x.FieldType == PictureType && x.UploadedDataId != null);

    /// <summary>The upload ids of the case's live free photos with a live upload, oldest first.</summary>
    internal static Task<List<int>> UploadIdsAsync(MicrotingDbContext sdk, int caseId, CancellationToken ct) =>
        WithLiveUpload(sdk, caseId).OrderBy(x => x.Id).Select(x => x.UploadedDataId!.Value).ToListAsync(ct);

    /// <summary>Whether the case has a live free photo with a live upload.</summary>
    internal static Task<bool> AnyAsync(MicrotingDbContext sdk, int caseId, CancellationToken ct) =>
        WithLiveUpload(sdk, caseId).AnyAsync(ct);

    private static IQueryable<ExtraFieldValue> WithLiveUpload(MicrotingDbContext sdk, int caseId) =>
        Live(sdk, [caseId])
            .Where(x => sdk.UploadedDatas.Any(u => u.Id == x.UploadedDataId && u.WorkflowState != Removed));

    /// <summary>
    /// The free photos of the cases as the report projector shapes an image (the derived _700_ and _300_ names; none
    /// when the upload has no stored file), by case, oldest first.
    /// </summary>
    internal static async Task<Dictionary<int, List<ComplianceReportImageModel>>> ImagesAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> caseIds, CancellationToken ct)
    {
        if (caseIds.Count == 0)
        {
            return [];
        }

        var rows = await (from photo in Live(sdk, caseIds)
                          join upload in sdk.UploadedDatas.AsNoTracking() on photo.UploadedDataId equals upload.Id
                          where upload.WorkflowState != Removed
                          orderby photo.Id
                          select new
                          {
                              photo.Id, CaseId = photo.CaseId!.Value, UploadedDataId = upload.Id, upload.Checksum,
                              upload.Extension, upload.FileName
                          })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.GroupBy(x => x.CaseId).ToDictionary(g => g.Key, g => g.Select(x =>
        {
            var stored = !string.IsNullOrEmpty(x.FileName);
            return new ComplianceReportImageModel
            {
                FieldValueId = x.Id,
                UploadedDataId = x.UploadedDataId,
                FileName = stored ? $"{x.UploadedDataId}_700_{x.Checksum}{x.Extension}" : null,
                ThumbnailFileName = stored ? $"{x.UploadedDataId}_300_{x.Checksum}{x.Extension}" : null
            };
        }).ToList());
    }

    /// <summary>
    /// Attaches a stored upload to the case as a free photo on <paramref name="pageId"/>, at the client's time, and
    /// turns the page's extras on (once) so the SDK's case read shows it.
    /// </summary>
    internal static async Task AddAsync(MicrotingDbContext sdk, Case sdkCase, int pageId, int uploadedDataId,
        DateTime doneAtUtc, CancellationToken ct)
    {
        var page = await sdk.CheckLists.SingleAsync(x => x.Id == pageId, ct).ConfigureAwait(false);
        if (page.ExtraFieldsEnabled != 1)
        {
            page.ExtraFieldsEnabled = 1;
            await page.Update(sdk).ConfigureAwait(false);
        }

        var pictureTypeId = await sdk.FieldTypes.AsNoTracking().Where(x => x.Type == FieldTypes.Picture)
            .Select(x => x.Id).FirstAsync(ct).ConfigureAwait(false);
        await new ExtraFieldValue
        {
            FieldType = PictureType,
            FieldTypeId = pictureTypeId,
            CaseId = sdkCase.Id,
            CheckListId = pageId,
            UploadedDataId = uploadedDataId,
            WorkerId = sdkCase.WorkerId,
            // The SDK's case read casts DoneAt: it must never be null.
            DoneAt = doneAtUtc,
            Date = doneAtUtc,
            Value = string.Empty
        }.Create(sdk).ConfigureAwait(false);
    }
}
