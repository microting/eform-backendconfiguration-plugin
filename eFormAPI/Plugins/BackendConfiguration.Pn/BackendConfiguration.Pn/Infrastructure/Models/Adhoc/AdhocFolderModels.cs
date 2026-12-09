#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System.Collections.Generic;

/// <summary>One row of GET adhoc/folders (spec §17.1): the tree is flat, ordered depth-first by SortOrder.</summary>
public sealed class AdhocFolderModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? ParentId { get; set; }
    public int SortOrder { get; set; }

    /// <summary>1 = top level, at most 3.</summary>
    public int Depth { get; set; }

    /// <summary>Live New/InProgress tasks directly in the folder, within the caller's property scope.</summary>
    public int OpenCount { get; set; }

    /// <summary><see cref="OpenCount"/> plus every live subfolder's.</summary>
    public int OpenCountInclSub { get; set; }
}

/// <summary>GET adhoc/folders/summary: open counts for "Alle opgaver" and "Uden mappe" in the caller's scope.</summary>
public sealed class AdhocFolderSummaryModel
{
    /// <summary>Live New/InProgress tasks in every folder and in none.</summary>
    public int AllOpenCount { get; set; }

    /// <summary>Live New/InProgress tasks without a folder.</summary>
    public int NoFolderOpenCount { get; set; }
}

public sealed class AdhocFolderCreateModel
{
    public string Name { get; set; } = "";

    /// <summary>Null = top level. A level-3 parent creates a sibling of it (W9).</summary>
    public int? ParentId { get; set; }
}

public sealed class AdhocFolderRenameModel
{
    public string Name { get; set; } = "";
}

public sealed class AdhocFolderMoveModel
{
    /// <summary>Null = top level ("Alle opgaver").</summary>
    public int? ParentId { get; set; }

    /// <summary>The sibling to land before; null = last.</summary>
    public int? BeforeId { get; set; }
}

public sealed class AdhocFolderDeleteResult
{
    public bool DryRun { get; set; }

    /// <summary>The folder and its live subfolders.</summary>
    public int FolderCount { get; set; }

    /// <summary>Live tasks in the subtree (all of them, not only the caller's), moved to "Uden mappe".</summary>
    public int MovedTaskCount { get; set; }
}

public sealed class AdhocTasksMoveModel
{
    public List<int> TaskIds { get; set; } = [];

    /// <summary>Null = "Uden mappe".</summary>
    public int? FolderId { get; set; }
}

public sealed class AdhocTasksMoveResult
{
    /// <summary>Tasks that actually changed folder (ones already there are skipped).</summary>
    public int Moved { get; set; }
}
