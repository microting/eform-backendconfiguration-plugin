using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace BackendConfiguration.Pn.Services.FieldFrequency;

#nullable enable

/// <summary>
/// The fields left out of one case's round, for the paths that save it: a left-out field has no value row and
/// takes no value.
/// </summary>
internal static class LeftOutFields
{
    public static readonly IReadOnlySet<int> None = new HashSet<int>();

    /// <summary>
    /// One SDK read for the case. On any error other than the caller's cancellation it logs an error and returns
    /// no fields, so the save takes the whole form, as it did before frequencies existed.
    /// </summary>
    public static async Task<IReadOnlySet<int>> ReadAsync(eFormCore.Core core, int caseId, ILogger logger,
        CancellationToken ct = default)
    {
        if (caseId <= 0) return None;
        try
        {
            var leftOut = await core.CaseExcludedFieldsRead([caseId]).ConfigureAwait(false);
            return leftOut.TryGetValue(caseId, out var ids) ? ids : None;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            logger.LogError(e,
                "Could not read the fields left out of case {CaseId}; the save takes the whole form", caseId);
            return None;
        }
    }
}
