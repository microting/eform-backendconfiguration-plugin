#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

/// <summary>
/// The property rules of the new Ejendomme page (R7): Name required; a duplicate is the same CHR and the same CVR on
/// another live property; the licence limits count the distinct numbers in use. An empty CHR or CVR is no number: it
/// is never a duplicate and never uses a licence. On an update only a number this save changes is checked, so rows
/// that already share a pair, or already exceed a limit, keep saving.
/// </summary>
public static class PropertyValidator
{
    public const string NameRequired = "PropertyNameRequired";
    public const string AlreadyExists = "PropertyAlreadyExists";
    public const string MaxChrNumbersReached = "MaxChrNumbersReached";
    public const string MaxCvrNumbersReached = "MaxCvrNumbersReached";

    /// <summary>Trimmed, or null when empty.</summary>
    public static string? Normalise(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// The first refusal's localization key, or null. <paramref name="current"/> is the property being updated
    /// (null on create); <paramref name="chr"/> and <paramref name="cvr"/> are normalised.
    /// </summary>
    public static async Task<string?> ValidateAsync(BackendConfigurationPnDbContext db, string? name, string? chr,
        string? cvr, Property? current, int maxChrNumbers, int maxCvrNumbers, CancellationToken ct = default)
    {
        if (Normalise(name) == null)
        {
            return NameRequired;
        }

        var others = db.Properties.AsNoTracking()
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed && x.Id != (current == null ? 0 : current.Id));
        var chrChanged = current == null || Normalise(current.CHR) != chr;
        var cvrChanged = current == null || Normalise(current.CVR) != cvr;

        if (chr != null && cvr != null && (chrChanged || cvrChanged)
            && await others.AnyAsync(x => x.CHR == chr && x.CVR == cvr, ct).ConfigureAwait(false))
        {
            return AlreadyExists;
        }

        if (chrChanged && chr != null
            && await ExceedsAsync(others.Select(x => x.CHR), chr, maxChrNumbers, ct).ConfigureAwait(false))
        {
            return MaxChrNumbersReached;
        }

        if (cvrChanged && cvr != null
            && await ExceedsAsync(others.Select(x => x.CVR), cvr, maxCvrNumbers, ct).ConfigureAwait(false))
        {
            return MaxCvrNumbersReached;
        }

        return null;
    }

    /// <summary>A number not yet in use while the distinct numbers in use already reach the limit.</summary>
    private static async Task<bool> ExceedsAsync(IQueryable<string> numbers, string number, int limit,
        CancellationToken ct)
    {
        var inUse = (await numbers.Where(x => x != null && x != "").Distinct().ToListAsync(ct).ConfigureAwait(false))
            .Select(x => x.Trim()).ToHashSet();
        return !inUse.Contains(number) && inUse.Count >= limit;
    }
}
