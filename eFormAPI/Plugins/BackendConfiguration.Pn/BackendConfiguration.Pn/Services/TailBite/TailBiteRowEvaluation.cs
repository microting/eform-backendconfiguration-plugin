/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Sentry;

/// <summary>
/// The outbreak evaluation of one registration's rows (§6.2) and the push for the outbreaks it opens: run for a new
/// registration, and again for the rows a cancel-close releases (D6), so both open outbreaks the same way.
/// </summary>
internal static class TailBiteRowEvaluation
{
    /// <summary>Evaluates the rows at the registration's EffectiveAt and writes the decisions; call it inside the property lock.</summary>
    public static async Task<IReadOnlyList<OutbreakOutcome>> EvaluateAsync(BackendConfigurationPnDbContext db, ITailBiteSnapshotLoader loader,
        ITailBiteDecisionWriter writer, int propertyId, int registrationId, DateTime effectiveAt, IReadOnlyList<int> rowIds)
    {
        var maxWindow = await MaxWindowAsync(db, propertyId);
        var snapshot = await loader.LoadAsync(propertyId, effectiveAt - maxWindow, effectiveAt + maxWindow);
        var decisions = OutbreakEvaluator.Evaluate(snapshot, effectiveAt, rowIds);
        var outcomes = await writer.ApplyAsync(propertyId, registrationId, decisions);
        return outcomes.Select(o => new OutbreakOutcome(o.OutbreakId, o.Opened)).ToList();
    }

    /// <summary>
    /// Pushes the opened outbreaks to the property's managers, after the commit. The write is committed by then, so a
    /// failing push must not turn the request into an error.
    /// </summary>
    public static async Task NotifyOpenedSafelyAsync(ITailBiteOutbreakNotifier? notifier, ILogger? logger, int propertyId,
        IReadOnlyList<OutbreakOutcome> outcomes)
    {
        if (notifier is null || !outcomes.Any(o => o.Opened)) return;
        try
        {
            await notifier.NotifyOpenedAsync(propertyId, outcomes);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger?.LogWarning(e, "Outbreak notification failed for property {PropertyId}", propertyId);
        }
    }

    // Loaded and reduced in memory: an empty Max over a translated join is not portable across providers.
    private static async Task<TimeSpan> MaxWindowAsync(BackendConfigurationPnDbContext db, int propertyId)
    {
        var windows = await db.TailBiteRules.Where(r => r.WorkflowState != Constants.WorkflowStates.Removed)
            .Join(TailBiteAreas.Query(db).Where(l => l.PropertyId == propertyId), r => r.PropertyLocationId, l => l.Id, (r, _) => r.WindowDays)
            .ToListAsync();
        return TimeSpan.FromDays(Math.Max(1, windows.DefaultIfEmpty(1).Max()));
    }
}
