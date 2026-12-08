#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;

using System.Collections.Generic;
using System.Linq;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// Pure tree arithmetic over an in-memory list of live folders (Id, ParentId, Name). A parent missing from the list
/// counts as the top level, so a list of live folders never walks into a removed one.
/// </summary>
internal static class AdhocFolderTree
{
    /// <summary>The separator of a folder path, as in the mockup ("Drift › Stalde › Stald 3").</summary>
    public const string Separator = " › ";

    /// <summary>1 for a top-level folder.</summary>
    public static int Depth(IReadOnlyList<AdhocFolder> all, int id) => Ancestry(all, id).Count;

    /// <summary>Levels from <paramref name="id"/> down to its deepest descendant; 1 for a leaf.</summary>
    public static int Height(IReadOnlyList<AdhocFolder> all, int id)
    {
        var children = all.Where(f => f.ParentId == id).ToList();
        return 1 + (children.Count == 0 ? 0 : children.Max(c => Height(all, c.Id)));
    }

    /// <summary>True when <paramref name="id"/> lies strictly below <paramref name="ancestorId"/>.</summary>
    public static bool IsDescendant(IReadOnlyList<AdhocFolder> all, int ancestorId, int id) =>
        Ancestry(all, id).Skip(1).Any(f => f.Id == ancestorId);

    /// <summary>Names from the top level down, joined with <see cref="Separator"/>.</summary>
    public static string Path(IReadOnlyList<AdhocFolder> all, int id) =>
        string.Join(Separator, Ancestry(all, id).AsEnumerable().Reverse().Select(f => f.Name));

    /// <summary>The folder and its descendants (pre-order).</summary>
    public static List<int> SubtreeIds(IReadOnlyList<AdhocFolder> all, int id)
    {
        var result = new List<int> { id };
        for (var i = 0; i < result.Count; i++)
        {
            var parent = result[i];
            result.AddRange(all.Where(f => f.ParentId == parent).Select(f => f.Id));
        }

        return result;
    }

    /// <summary>The folder, its parent, …, up to the top level. Empty when <paramref name="id"/> is not in the list.</summary>
    private static List<AdhocFolder> Ancestry(IReadOnlyList<AdhocFolder> all, int id)
    {
        var byId = all.ToDictionary(f => f.Id);
        var chain = new List<AdhocFolder>();
        int? current = id;
        // The guard stops a corrupt cycle from looping forever.
        while (current is { } c && byId.TryGetValue(c, out var folder) && chain.Count <= all.Count)
        {
            chain.Add(folder);
            current = folder.ParentId;
        }

        return chain;
    }
}
