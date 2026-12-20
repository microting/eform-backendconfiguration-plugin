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

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>What Halebid still points at on the shared areas, so its row there cannot be removed (spec §2).</summary>
public interface ITailBiteAreaGuard
{
    /// <summary>
    /// True while any of the areas has a live rule, an open outbreak, a pig count or a registration row. A registration
    /// that was cancelled still points at its areas.
    /// </summary>
    Task<bool> InUseAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct = default);
}

public class TailBiteAreaGuard(BackendConfigurationPnDbContext db) : ITailBiteAreaGuard
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public async Task<bool> InUseAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct = default)
    {
        if (areaIds.Count == 0) return false;
        var ids = areaIds.ToList();
        return await db.TailBiteRules.AnyAsync(x => ids.Contains(x.PropertyLocationId) && x.WorkflowState != Removed, ct)
               || await db.TailBiteOutbreaks.AnyAsync(x => ids.Contains(x.PropertyLocationId) && x.ClosedAt == null
                                                           && x.WorkflowState != Removed, ct)
               || await db.TailBiteOccupancies.AnyAsync(x => ids.Contains(x.PropertyLocationId) && x.WorkflowState != Removed, ct)
               || await db.TailBiteRegistrationLocations.AnyAsync(x => ids.Contains(x.PropertyLocationId) && x.WorkflowState != Removed, ct);
    }
}
