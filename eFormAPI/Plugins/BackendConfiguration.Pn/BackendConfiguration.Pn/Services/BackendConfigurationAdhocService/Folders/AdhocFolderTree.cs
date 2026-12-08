#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;

using System.Collections.Generic;
using System.Linq;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// Pure tree arithmetic over an in-memory list of live folders (Id, ParentId, Name), indexed once. A parent missing
/// from the list counts as the top level, so a list of live folders never walks into a removed one. Every walk carries
/// a visited set: a corrupt cycle in the data ends the walk instead of looping or overflowing the stack.
/// </summary>
internal sealed class AdhocFolderTree
{
    /// <summary>The separator of a folder path, as in the mockup ("Drift › Stalde › Stald 3").</summary>
    public const string Separator = " › ";

    private readonly Dictionary<int, AdhocFolder> _byId;
    private readonly ILookup<int, AdhocFolder> _childrenOf;

    public AdhocFolderTree(IEnumerable<AdhocFolder> folders)
    {
        _byId = folders.ToDictionary(f => f.Id);
        _childrenOf = _byId.Values.Where(f => f.ParentId != null).ToLookup(f => f.ParentId!.Value);
    }

    public IEnumerable<AdhocFolder> All => _byId.Values;

    public bool Contains(int id) => _byId.ContainsKey(id);

    public AdhocFolder this[int id] => _byId[id];

    /// <summary>Live children of <paramref name="parentId"/>; null = the top level (including orphans).</summary>
    public IEnumerable<AdhocFolder> ChildrenOf(int? parentId) => parentId is { } id
        ? _childrenOf[id]
        : _byId.Values.Where(f => f.ParentId == null || !_byId.ContainsKey(f.ParentId.Value));

    /// <summary>1 for a top-level folder.</summary>
    public int Depth(int id) => Ancestry(id).Count;

    /// <summary>Levels from <paramref name="id"/> down to its deepest descendant; 1 for a leaf.</summary>
    public int Height(int id) => Height(id, []);

    /// <summary>True when <paramref name="id"/> lies strictly below <paramref name="ancestorId"/>.</summary>
    public bool IsDescendant(int ancestorId, int id) => Ancestry(id).Skip(1).Any(f => f.Id == ancestorId);

    /// <summary>Names from the top level down, joined with <see cref="Separator"/>.</summary>
    public string Path(int id) =>
        string.Join(Separator, Ancestry(id).AsEnumerable().Reverse().Select(f => f.Name));

    /// <summary>The folder and its descendants (breadth-first).</summary>
    public List<int> SubtreeIds(int id)
    {
        var result = new List<int> { id };
        var visited = new HashSet<int> { id };
        for (var i = 0; i < result.Count; i++)
        {
            result.AddRange(_childrenOf[result[i]].Select(f => f.Id).Where(visited.Add));
        }

        return result;
    }

    private int Height(int id, HashSet<int> visited)
    {
        if (!visited.Add(id))
        {
            return 0;
        }

        var children = _childrenOf[id].ToList();
        return 1 + (children.Count == 0 ? 0 : children.Max(c => Height(c.Id, visited)));
    }

    /// <summary>The folder, its parent, …, up to the top level. Empty when <paramref name="id"/> is not in the list.</summary>
    private List<AdhocFolder> Ancestry(int id)
    {
        var chain = new List<AdhocFolder>();
        var visited = new HashSet<int>();
        int? current = id;
        while (current is { } c && visited.Add(c) && _byId.TryGetValue(c, out var folder))
        {
            chain.Add(folder);
            current = folder.ParentId;
        }

        return chain;
    }
}
