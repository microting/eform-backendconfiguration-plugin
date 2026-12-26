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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// One Halebid place, read from the property's shared areas: the shape Halebid's readers had before the areas were
/// shared. Init-only, so EF composes a <c>Where</c> on it.
/// </summary>
public sealed class TailBiteArea
{
    public int Id { get; init; }
    public int PropertyId { get; init; }
    /// <summary>Halebid's parent: null only for the root; see <see cref="TailBiteAreas.Query"/>.</summary>
    public int? ParentId { get; init; }
    public string Name { get; init; } = "";
    public int SortOrder { get; init; }
    public string? QrCode { get; init; }
    public string? WorkflowState { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public bool IsRoot { get; init; }
}

/// <summary>
/// Halebid's places on the shared areas. The root is the property's <see cref="PropertyLocationKind.PropertyRoot"/>
/// area; a top-level Halebid area is stored with no parent and read under the root.
/// </summary>
public static class TailBiteAreas
{
    /// <summary>Tags every read of <see cref="Query"/>.</summary>
    public const string Tag = "tailbite-areas";

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// Every property's root, plus every area with a <see cref="LocationModule.TailBite"/> row in any state.
    /// An area is removed when the area or its Halebid row is, or when it is closed ("Afslut", <c>ClosedAt</c>): the
    /// app has no closed state, and the close bumps the area's UpdatedAt, so its delta sync picks it up. A live area
    /// keeps its stored parent only while that parent is open and it and its Halebid row are live; a removed area keeps it while the parent has a Halebid row in any
    /// state, so history keeps its path. Anything else hangs under the root. UpdatedAt is the later of the area's and
    /// its Halebid row's.
    /// </summary>
    public static IQueryable<TailBiteArea> Query(BackendConfigurationPnDbContext db)
    {
        var rows = db.PropertyLocationModules.Where(m => m.Module == LocationModule.TailBite);
        return (from a in db.PropertyLocations
                where a.Kind == PropertyLocationKind.PropertyRoot || rows.Any(m => m.PropertyLocationId == a.Id)
                let isRoot = a.Kind == PropertyLocationKind.PropertyRoot
                let live = a.WorkflowState != Removed && a.ClosedAt == null
                           && !rows.Any(m => m.PropertyLocationId == a.Id && m.WorkflowState == Removed)
                let rootId = db.PropertyLocations
                    .Where(r => r.PropertyId == a.PropertyId && r.Kind == PropertyLocationKind.PropertyRoot
                                && r.WorkflowState != Removed)
                    .OrderBy(r => r.Id)
                    .Select(r => (int?)r.Id).FirstOrDefault()
                let parentLive = db.PropertyLocations.Any(p => p.Id == a.ParentId && p.WorkflowState != Removed
                                                               && p.ClosedAt == null)
                                 && rows.Any(m => m.PropertyLocationId == a.ParentId && m.WorkflowState != Removed)
                let parentInHalebid = rows.Any(m => m.PropertyLocationId == a.ParentId)
                let rowUpdatedAt = rows.Where(m => m.PropertyLocationId == a.Id).Max(m => m.UpdatedAt)
                select new TailBiteArea
                {
                    Id = a.Id,
                    PropertyId = a.PropertyId,
                    ParentId = isRoot ? null : (live ? parentLive : parentInHalebid) ? a.ParentId : rootId,
                    Name = a.Name,
                    SortOrder = a.SortOrder,
                    QrCode = a.QrCode,
                    WorkflowState = live ? a.WorkflowState : Removed,
                    UpdatedAt = rowUpdatedAt > a.UpdatedAt ? rowUpdatedAt : a.UpdatedAt,
                    IsRoot = isRoot
                })
            .TagWith(Tag);
    }

    /// <summary>The property's live root area, or null before Halebid was first switched on.</summary>
    public static Task<PropertyLocation?> RootAsync(BackendConfigurationPnDbContext db, int propertyId,
        CancellationToken ct = default) =>
        db.PropertyLocations.TagWith(Tag)
            .Where(x => x.PropertyId == propertyId && x.Kind == PropertyLocationKind.PropertyRoot
                        && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>The parent to store for Halebid's parent <paramref name="parentId"/>: the root is stored as none.</summary>
    public static int? StoredParent(int parentId, int rootId) => parentId == rootId ? null : parentId;

    /// <summary>A top-level area is a stable; anything deeper is a room.</summary>
    public static PropertyLocationKind KindFor(int? storedParentId) =>
        storedParentId is null ? PropertyLocationKind.Stable : PropertyLocationKind.Room;
}
