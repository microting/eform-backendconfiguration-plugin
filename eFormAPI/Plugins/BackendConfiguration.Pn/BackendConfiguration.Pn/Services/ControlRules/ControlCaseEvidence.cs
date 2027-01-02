#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.SdkCases;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>
/// C1: the photos of a round that a rule and its follow-up see. The free photos ("Tilføj kommentar eller billede")
/// are the envelope entries marked free; only a new app sends them, so a case without one reads as before C1.
/// </summary>
internal static class ControlCaseEvidence
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The most photos a follow-up carries.</summary>
    internal const int MaxFollowUpPhotos = 10;

    /// <summary>The upload ids of the case's free photos, in slot order.</summary>
    internal static IReadOnlyList<int> FreePhotoIds(string? customJson) =>
        SdkCaseEnvelopes.TryParse(customJson ?? string.Empty)?.EventPhotos?
            .Where(p => p.Free == true && p.UploadedDataId > 0)
            .OrderBy(p => p.Slot)
            .Select(p => p.UploadedDataId)
            .ToList() ?? [];

    /// <summary>Whether the case has a free photo with a live upload.</summary>
    internal static async Task<bool> HasFreePhotoAsync(MicrotingDbContext sdk, string? customJson,
        CancellationToken ct)
    {
        var ids = FreePhotoIds(customJson);
        return ids.Count > 0 && await sdk.UploadedDatas.AsNoTracking()
            .AnyAsync(u => ids.Contains(u.Id) && u.WorkflowState != Removed, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The live photos a follow-up carries, as (storage name, extension): the uploads of the case's Picture fields in
    /// <paramref name="fieldIds"/> and its free photos, each once, in upload order (UploadedData id), at most
    /// <see cref="MaxFollowUpPhotos"/>. <paramref name="withLogbookFreePhotos"/> (a logbook entry's case only, LB-G5)
    /// adds the entry's free photos, kept as SDK extras.
    /// </summary>
    internal static async Task<IReadOnlyList<(string FileName, string Extension)>> FollowUpPhotosAsync(
        MicrotingDbContext sdk, int caseId, string? customJson, IReadOnlyCollection<int>? fieldIds,
        bool withLogbookFreePhotos = false, CancellationToken ct = default)
    {
        var fieldUploads = await sdk.FieldValues.AsNoTracking()
            .Where(v => v.CaseId == caseId && v.WorkflowState != Removed && v.UploadedDataId != null
                        && v.FieldId != null && (fieldIds == null || fieldIds.Contains(v.FieldId.Value))
                        && v.Field.FieldType.Type == FieldTypes.Picture)
            .OrderBy(v => v.Id)
            .Select(v => v.UploadedDataId!.Value)
            .ToListAsync(ct).ConfigureAwait(false);
        var logbookFree = withLogbookFreePhotos
            ? await LogbookFreePhotos.UploadIdsAsync(sdk, caseId, ct).ConfigureAwait(false)
            : [];
        var ids = fieldUploads.Concat(FreePhotoIds(customJson)).Concat(logbookFree).Distinct().Order().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var uploads = await sdk.UploadedDatas.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.WorkflowState != Removed && u.FileName != null)
            .Select(u => new { u.Id, u.FileName, u.Extension })
            .ToListAsync(ct).ConfigureAwait(false);
        var byId = uploads.ToDictionary(u => u.Id);
        return ids.Where(byId.ContainsKey)
            .Select(id => (byId[id].FileName!, byId[id].Extension ?? ""))
            .Take(MaxFollowUpPhotos)
            .ToList();
    }

    /// <summary>The content type of a stored photo's extension (".png" or "png" is PNG; anything else JPEG).</summary>
    internal static string ContentTypeOf(string extension) =>
        extension.TrimStart('.').Equals("png", System.StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
}
