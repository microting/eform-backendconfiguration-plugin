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
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>The reports on the tail-bite Reports tab, one method per report card. Every report is for a tail-bite manager of the property.</summary>
public interface ITailBiteReportsService
{
    /// <summary>The <paramref name="months"/> (1..36) before today in Copenhagen: how often each risk factor was answered yes.</summary>
    Task<TailBiteFactorReport> FactorsAsync(int callerSiteId, int propertyId, int months);

    /// <summary>The <paramref name="months"/> (1..36) before today in Copenhagen: per action type, days to the next bite in the same pen.</summary>
    Task<TailBiteActionEffectReport> ActionEffectAsync(int callerSiteId, int propertyId, int months);
}

public class TailBiteReportsService(BackendConfigurationPnDbContext db, ITailBiteAccess access, TimeProvider clock) : ITailBiteReportsService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int MaxMonths = 36;

    public async Task<TailBiteFactorReport> FactorsAsync(int callerSiteId, int propertyId, int months)
    {
        if (months is < 1 or > MaxMonths) throw new TailBiteValidationException($"Months must be between 1 and {MaxMonths}.");
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);

        var now = clock.GetUtcNow().UtcDateTime;
        var today = ComplianceFutureTaskGuard.TodayInCopenhagen(now);
        var from = ComplianceFutureTaskGuard.UtcFromCopenhagen(today.AddMonths(-months)); // Utc kind
        // A query, not a list: counted here and reused below as a subquery.
        var outbreakIds = db.TailBiteOutbreaks
            .Where(o => o.PropertyId == propertyId && o.WorkflowState != Removed && o.OpenedAt >= from)
            .Select(o => o.Id);
        var outbreakCount = await outbreakIds.CountAsync();
        // One live assessment per outbreak; DistinctBy guards the counts should a second one ever exist.
        var answers = (await db.TailBiteRiskAssessments.AsNoTracking()
                .Where(a => a.WorkflowState != Removed && outbreakIds.Contains(a.OutbreakId))
                .OrderBy(a => a.Id)
                .ToListAsync())
            .DistinctBy(a => a.OutbreakId)
            .Select(a => FactorAnswers.FromAssessment(a).ToDictionary())
            .ToList();

        var factors = Enum.GetValues<TailBiteFactor>()
            .Select(f => new TailBiteFactorCount(f, answers.Count(a => a[f])))
            .OrderByDescending(f => f.Yes) // stable: a tie keeps the factor order
            .ToList();
        return new TailBiteFactorReport(from, now, outbreakCount, answers.Count, outbreakCount - answers.Count, factors);
    }

    public Task<TailBiteActionEffectReport> ActionEffectAsync(int callerSiteId, int propertyId, int months)
        => throw new NotImplementedException();
}
