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
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>The properties a site sees in the cross-property reports: those where it is a tail-bite manager and tail biting is enabled.</summary>
internal static class TailBiteManagedProperties
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>Their ids in ascending order, narrowed to <paramref name="propertyId"/> when given. The manager test is TailBiteAccess.IsManagerAsync's: an active PropertyWorker row with TailBiteManager.</summary>
    public static Task<List<int>> EnabledAsync(BackendConfigurationPnDbContext db, int siteId, int? propertyId = null) =>
        db.TailBiteProperties.AsNoTracking()
            .Where(t => t.Enabled && (propertyId == null || t.PropertyId == propertyId))
            .Where(t => db.PropertyWorkers.Any(pw => pw.PropertyId == t.PropertyId && pw.WorkerId == siteId
                                                     && pw.TailBiteManager && pw.WorkflowState != Removed))
            .Select(t => t.PropertyId).Distinct().OrderBy(id => id)
            .ToListAsync();
}
