// Nullable annotations off, as in EventsGrpcService.cs where this code lived.
#nullable disable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.SdkCases;

/// <summary>
/// Writes worker answers into an SDK case, as <c>EventsGrpcService.SetFieldValue</c> always has: the value row of
/// (case, field), the worker's value in its storage form, then <c>core.CaseUpdate</c> and
/// <c>core.CaseUpdateFieldValues</c>. Extracted (L3) so the logbook entries write exactly the same way.
/// </summary>
internal static class SdkCaseFieldWriter
{
    /// <summary>
    /// The FieldValues row PK of (case, field), 0 when there is none. <c>Core.CaseUpdate</c>'s wire format is
    /// "[fieldValueId]|[value]", where fieldValueId is that PK, not the eForm field id.
    /// </summary>
    internal static Task<int> ValueRowIdAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int caseId, int fieldId) =>
        sdkDbContext.FieldValues
            .Where(fv => fv.CaseId == caseId && fv.FieldId == fieldId)
            .Select(fv => fv.Id)
            .FirstOrDefaultAsync();

    /// <summary>The SDK field type name of a field (null when unknown).</summary>
    internal static Task<string> FieldTypeNameAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int fieldId) =>
        sdkDbContext.Fields
            .Where(f => f.Id == fieldId)
            .Join(sdkDbContext.FieldTypes,
                f => f.FieldTypeId,
                ft => ft.Id,
                (f, ft) => ft.Type)
            .FirstOrDefaultAsync();

    /// <summary>
    /// <c>core.CaseUpdate</c> with the "rowId|value" pairs, then, only when it succeeded, <c>CaseUpdateFieldValues</c>.
    /// False when <c>CaseUpdate</c> answered false (it swallows its own failures).
    /// </summary>
    internal static async Task<bool> ApplyAsync(eFormCore.Core core, int caseId, List<string> fieldValuePairs,
        Language language)
    {
        if (!await core.CaseUpdate(caseId, fieldValuePairs, []).ConfigureAwait(false))
        {
            return false;
        }

        await core.CaseUpdateFieldValues(caseId, language).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Normalize an incoming SetFieldValue value into the canonical wire form
    /// the angular admin path produces. The reference implementation is
    /// <c>CaseUpdateHelper.GetFieldValuesByRequestField</c>
    /// (eFormApi.BasePn/Infrastructure/Helpers/CaseUpdateHelper.cs:63-186); the
    /// SDK lookups expect:
    ///   * CheckBox  → "checked" / "unchecked" (SqlController.cs:1303-1310,
    ///     2249-2261). Anything truthy ("1", "true", "checked", "yes", "ja") →
    ///     "checked"; anything falsy or empty → "unchecked".
    ///   * SingleSelect / MultiSelect → <c>FieldOption.Key</c> (numeric
    ///     option id), not the localized translation text. SDK matches on
    ///     <c>FieldOption.Key == FieldValue.Value</c> at SqlController.cs:3787
    ///     and 3812. If the caller sent a label instead of a key, we resolve
    ///     it via FieldOptionTranslations against the language (any language
    ///     match counts — labels are unique within a field), and fall back to
    ///     the raw value if no match is found.
    /// All other field types pass through unchanged.
    /// </summary>
    internal static async Task<string> CanonicalizeAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int fieldId,
        string fieldTypeName,
        string rawValue,
        int languageId)
    {
        if (string.IsNullOrEmpty(fieldTypeName))
        {
            return rawValue;
        }

        switch (fieldTypeName)
        {
            case Microting.eForm.Infrastructure.Constants.Constants.FieldTypes.CheckBox:
            {
                var v = rawValue.Trim();
                if (v.Length == 0)
                {
                    return "unchecked";
                }
                var lower = v.ToLowerInvariant();
                if (lower is "1" or "true" or "checked" or "yes" or "ja")
                {
                    return "checked";
                }
                if (lower is "0" or "false" or "unchecked" or "no" or "nej")
                {
                    return "unchecked";
                }
                // Unknown literal — pass through; the SDK's default branch
                // (SqlController.cs:1309) preserves whatever was stored.
                return v;
            }

            case Microting.eForm.Infrastructure.Constants.Constants.FieldTypes.SingleSelect:
            {
                if (string.IsNullOrEmpty(rawValue))
                {
                    return rawValue;
                }
                return await ResolveOptionKeyAsync(
                    sdkDbContext, fieldId, rawValue, languageId).ConfigureAwait(false);
            }

            case Microting.eForm.Infrastructure.Constants.Constants.FieldTypes.MultiSelect:
            {
                if (string.IsNullOrEmpty(rawValue))
                {
                    return rawValue;
                }
                // MultiSelect wire format is pipe-joined keys (SqlController.cs:3804).
                // Resolve each segment independently so callers may send either keys,
                // labels, or any mix.
                var segments = rawValue.Split('|');
                var resolved = new List<string>(segments.Length);
                foreach (var seg in segments)
                {
                    if (string.IsNullOrEmpty(seg))
                    {
                        resolved.Add(seg);
                        continue;
                    }
                    resolved.Add(await ResolveOptionKeyAsync(
                        sdkDbContext, fieldId, seg, languageId).ConfigureAwait(false));
                }
                return string.Join("|", resolved);
            }

            default:
                return rawValue;
        }
    }

    /// <summary>
    /// Map a single SingleSelect/MultiSelect input value back to the
    /// canonical <c>FieldOption.Key</c>. Order of resolution:
    ///   1. If <paramref name="rawValue"/> parses as a non-negative integer,
    ///      treat it as an index into the ordered options list (FieldOptions
    ///      for this field, ordered by DisplayOrder ascending — same ordering
    ///      the read side uses in <c>EventsGrpcService.AppendKeyValuePairOptions</c>).
    ///      This is the Flutter wire format produced by
    ///      <c>_MultiSelectFieldState._encode</c> /
    ///      <c>_SingleSelectFieldState._encode</c> in
    ///      <c>form_fields_block.dart</c>. Index resolution runs FIRST
    ///      because option keys frequently look like small integers
    ///      ("1", "2", "3" — see SqlController CheckListCreate seeding) and
    ///      a naive "is this an existing Key?" check at step 1 would
    ///      ambiguously consume the Flutter index "1" as Key="1" (the
    ///      FIRST option) when the worker actually tapped the SECOND option
    ///      (index 1). Putting indices first is unambiguous because mobile
    ///      callers (the only ones routed through this gRPC service) ALWAYS
    ///      send indices.
    ///   2. Otherwise, if <paramref name="rawValue"/> matches an existing
    ///      FieldOption.Key for this field, return it as-is — non-mobile
    ///      callers (e.g. tooling exercising SetFieldValue directly) that
    ///      send non-integer keys fall through here.
    ///   3. Otherwise, look up FieldOptionTranslations by Text == rawValue
    ///      for this field. Match on the requested language first; if no
    ///      hit, fall back to any language (translations of the same option
    ///      across languages are mutually exclusive at the Key level).
    ///   4. If nothing matched, return the raw value unchanged so the SDK's
    ///      existing not-found behaviour (newValue stays empty) is preserved —
    ///      diagnosing the failure shifts to the CaseUpdateFieldValues read
    ///      path rather than corrupting writes.
    /// </summary>
    private static async Task<string> ResolveOptionKeyAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int fieldId,
        string rawValue,
        int languageId)
    {
        // Step 1 — Flutter index-based encoding. The mobile client emits
        // positions in the ordered options list (see AppendKeyValuePairOptions
        // for the read-side symmetric encoding). FieldOption.DisplayOrder is
        // a string in the SDK schema; parse defensively with int.MaxValue
        // fallback so unparseable rows sort last — mirroring the read path.
        // Indices take precedence over direct key matches to avoid the
        // collision documented in the contract block above.
        if (int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var index) && index >= 0)
        {
            var orderedKeys = await sdkDbContext.FieldOptions
                .Where(fo => fo.FieldId == fieldId
                             && fo.WorkflowState !=
                                Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
                .Select(fo => new { fo.Key, fo.DisplayOrder })
                .ToListAsync()
                .ConfigureAwait(false);

            var ordered = orderedKeys
                .OrderBy(x => int.TryParse(x.DisplayOrder, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue)
                .Select(x => x.Key)
                .ToList();

            if (index < ordered.Count)
            {
                var keyAtIndex = ordered[index];
                if (!string.IsNullOrEmpty(keyAtIndex))
                {
                    return keyAtIndex;
                }
            }
        }

        // Step 2 — caller already sent a key (non-integer, or integer that
        // didn't resolve as an index above).
        var keyMatch = await sdkDbContext.FieldOptions
            .Where(fo => fo.FieldId == fieldId
                         && fo.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed
                         && fo.Key == rawValue)
            .Select(fo => fo.Key)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        if (!string.IsNullOrEmpty(keyMatch))
        {
            return keyMatch;
        }

        // Step 3a — translate label → key, prefer the requested language.
        var preferred = await (
            from fo in sdkDbContext.FieldOptions
            join fot in sdkDbContext.FieldOptionTranslations
                on fo.Id equals fot.FieldOptionId
            where fo.FieldId == fieldId
                  && fo.WorkflowState !=
                     Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed
                  && fot.LanguageId == languageId
                  && fot.Text == rawValue
            select fo.Key
        ).FirstOrDefaultAsync().ConfigureAwait(false);
        if (!string.IsNullOrEmpty(preferred))
        {
            return preferred;
        }

        // Step 3b — fall back to any language (handles flutter clients that
        // request a different locale than the worker's primary).
        var anyLang = await (
            from fo in sdkDbContext.FieldOptions
            join fot in sdkDbContext.FieldOptionTranslations
                on fo.Id equals fot.FieldOptionId
            where fo.FieldId == fieldId
                  && fo.WorkflowState !=
                     Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed
                  && fot.Text == rawValue
            select fo.Key
        ).FirstOrDefaultAsync().ConfigureAwait(false);
        if (!string.IsNullOrEmpty(anyLang))
        {
            return anyLang;
        }

        // Step 4 — no match; pass through.
        return rawValue;
    }
}
