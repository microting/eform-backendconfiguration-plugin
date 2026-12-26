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

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The writes and the shared reads on a property's areas (<see cref="PropertyLocation"/>), whichever module uses
/// them. An area is live while its own row is live; a module uses it while that module's row is live.
/// </summary>
public static class SharedAreaStore
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int SortStep = 1024;

    /// <summary>
    /// The areas every picker and reader offers, on every property: live, open (no <c>ClosedAt</c>, "Afslut") and on a
    /// live property; with a <paramref name="module"/>, only those that module uses. The property root is among them.
    /// Writes that must also see closed areas (delete, the same-name rule, the property clean-up) and name lookups for
    /// history read the table themselves.
    /// </summary>
    public static IQueryable<PropertyLocation> LiveAndOpen(BackendConfigurationPnDbContext db,
        LocationModule? module = null)
    {
        var areas = db.PropertyLocations.Where(x => x.WorkflowState != Removed && x.ClosedAt == null
            && db.Properties.Any(p => p.Id == x.PropertyId && p.WorkflowState != Removed));
        return module is { } used
            ? areas.Where(x => x.Modules.Any(m => m.Module == used && m.WorkflowState != Removed))
            : areas;
    }

    /// <summary><see cref="LiveAndOpen(BackendConfigurationPnDbContext, LocationModule?)"/> on one property.</summary>
    public static IQueryable<PropertyLocation> LiveAndOpen(BackendConfigurationPnDbContext db, int propertyId,
        LocationModule? module = null) =>
        LiveAndOpen(db, module).Where(x => x.PropertyId == propertyId);

    /// <summary>
    /// The area and every live area below it, of any module and closed or not, parents before their children.
    /// </summary>
    public static async Task<List<int>> SubtreeAsync(BackendConfigurationPnDbContext db, int propertyId, int areaId,
        CancellationToken ct = default)
    {
        var children = (await db.PropertyLocations.AsNoTracking()
                .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
                .Select(x => new { x.Id, x.ParentId })
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => x.ParentId != null)
            .ToLookup(x => x.ParentId!.Value, x => x.Id);
        return Descendants(children, areaId);
    }

    /// <summary>
    /// <paramref name="rootId"/> and every id below it in <paramref name="children"/> (parent → children), parents
    /// before their children; a cycle is walked once.
    /// </summary>
    public static List<int> Descendants(ILookup<int, int> children, int rootId)
    {
        var order = new List<int> { rootId };
        var seen = new HashSet<int> { rootId };
        for (var i = 0; i < order.Count; i++)
        {
            order.AddRange(children[order[i]].Where(seen.Add));
        }

        return order;
    }

    /// <summary>
    /// The live area named <paramref name="name"/> (<see cref="SameName"/>) that has the stored parent
    /// <paramref name="parentId"/>, other than <paramref name="exceptId"/>, or null. The property's
    /// <see cref="PropertyLocationKind.PropertyRoot"/> is no one's sibling. A closed area keeps its name, so it is
    /// found too and can always be reopened.
    /// </summary>
    public static async Task<PropertyLocation?> FindSiblingAsync(BackendConfigurationPnDbContext db, int propertyId,
        int? parentId, string name, int? exceptId, CancellationToken ct = default) =>
        (await FindSiblingsAsync(db, propertyId, parentId, [name], exceptId, ct).ConfigureAwait(false))
        .FirstOrDefault();

    /// <summary>
    /// <see cref="FindSiblingAsync"/> for many names in one read: the siblings that take any of
    /// <paramref name="names"/>, in name order.
    /// </summary>
    public static async Task<List<PropertyLocation>> FindSiblingsAsync(BackendConfigurationPnDbContext db,
        int propertyId, int? parentId, IReadOnlyCollection<string> names, int? exceptId, CancellationToken ct = default)
    {
        var siblings = await db.PropertyLocations.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.ParentId == parentId && x.WorkflowState != Removed
                        && x.Kind != PropertyLocationKind.PropertyRoot && x.Id != exceptId)
            .ToListAsync(ct).ConfigureAwait(false);
        return siblings.Where(x => names.Any(n => SameName(x.Name, n)))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id).ToList();
    }

    /// <summary>
    /// Lets <paramref name="module"/> use the area. A removed row is revived, because (area, module) is unique;
    /// a live row is left alone.
    /// </summary>
    public static async Task AddModuleAsync(BackendConfigurationPnDbContext db, int areaId, LocationModule module,
        CancellationToken ct = default)
    {
        var row = await db.PropertyLocationModules
            .FirstOrDefaultAsync(x => x.PropertyLocationId == areaId && x.Module == module, ct).ConfigureAwait(false);
        if (row is null)
        {
            await new PropertyLocationModule { PropertyLocationId = areaId, Module = module }.Create(db)
                .ConfigureAwait(false);
            return;
        }

        if (row.WorkflowState != Removed)
        {
            return;
        }

        row.WorkflowState = Constants.WorkflowStates.Created;
        await row.Update(db).ConfigureAwait(false);
    }

    /// <summary>
    /// With a <paramref name="module"/>: removes that module's rows of the areas, then, children first, every area
    /// that no module uses any more and that has no area left below it. Another module's rows, and the areas they
    /// keep, stay. With none: removes every module's rows and every area of the subtree.
    /// </summary>
    public static async Task SoftDeleteAsync(BackendConfigurationPnDbContext db, IReadOnlyList<int> subtree,
        LocationModule? module, CancellationToken ct = default)
    {
        var areas = await db.PropertyLocations.Where(x => subtree.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var modules = await db.PropertyLocationModules
            .Where(x => subtree.Contains(x.PropertyLocationId) && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var row in modules.Where(x => module is null || x.Module == module))
        {
            await row.Delete(db).ConfigureAwait(false);
        }

        var kept = modules.Where(x => module is not null && x.Module != module)
            .Select(x => x.PropertyLocationId).ToHashSet();
        foreach (var id in subtree.AsEnumerable().Reverse())
        {
            var area = areas[id];
            if (kept.Contains(id))
            {
                if (area.ParentId is { } parentId)
                {
                    kept.Add(parentId);
                }

                continue;
            }

            await area.Delete(db).ConfigureAwait(false);
        }
    }

    /// <summary>The longest area name "Områder" accepts.</summary>
    public const int MaxNameLength = 250;

    /// <summary>A name "Områder" would accept for an area: not blank, at most <see cref="MaxNameLength"/> once trimmed.</summary>
    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= MaxNameLength;

    /// <summary>Equal names: trimmed, case ignored.</summary>
    public static bool SameName(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The live top-level areas of a property, closed or not (the property root aside).</summary>
    public static IQueryable<PropertyLocation> TopLevel(BackendConfigurationPnDbContext db, int propertyId) =>
        db.PropertyLocations.Where(x => x.PropertyId == propertyId && x.ParentId == null && x.WorkflowState != Removed
                                        && x.Kind != PropertyLocationKind.PropertyRoot);

    /// <summary>A new top-level area of the kind at the end of its siblings.</summary>
    public static async Task<PropertyLocation> CreateTopLevelAsync(BackendConfigurationPnDbContext db, int propertyId,
        PropertyLocationKind kind, string name, CancellationToken ct = default)
    {
        var last = await TopLevel(db, propertyId).MaxAsync(x => (int?)x.SortOrder, ct).ConfigureAwait(false);
        var area = new PropertyLocation
        {
            PropertyId = propertyId, Kind = kind, Name = name, SortOrder = (last ?? 0) + SortStep
        };
        await area.Create(db).ConfigureAwait(false);
        return area;
    }

    /// <summary>The name, or "&lt;navn&gt; (2)" (then 3, …) while it is taken.</summary>
    public static string FreeName(IReadOnlySet<string> taken, string name)
    {
        var free = name;
        for (var n = 2; taken.Contains(free); n++)
        {
            free = $"{name} ({n})";
        }

        return free;
    }
}
