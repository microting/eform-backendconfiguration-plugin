#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;

using System.Collections.Generic;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;

/// <summary>
/// Customer-wide Adhoc folders (spec §12): at most three levels, soft-deleted, tasks moved without touching
/// <c>EditVersion</c>. Managing folders needs a leader role somewhere (decision I1); moving a task needs a leader role
/// on its property.
/// </summary>
public interface IAdhocFolderService
{
    /// <summary>Every live folder, flat, ordered depth-first by SortOrder, with open counts in the caller's scope.</summary>
    Task<List<AdhocFolderModel>> GetTree(AdhocActor actor);

    /// <summary>
    /// The open counts of the tree's two fixed rows: "Alle opgaver" (every folder and none) and "Uden mappe", in the
    /// same scope as <see cref="GetTree"/>.
    /// </summary>
    Task<AdhocFolderSummaryModel> GetSummary(AdhocActor actor);

    Task<AdhocFolderModel> Create(AdhocActor actor, AdhocFolderCreateModel model);

    Task<AdhocFolderModel> Rename(AdhocActor actor, int folderId, AdhocFolderRenameModel model);

    /// <summary>Re-parents and/or reorders; refused with <see cref="AdhocFolderValidationException"/> by the W11 rules.</summary>
    Task Move(AdhocActor actor, int folderId, AdhocFolderMoveModel model);

    /// <summary>Removes the folder and its subtree and moves every task in it to "Uden mappe"; dry run only counts.</summary>
    Task<AdhocFolderDeleteResult> Delete(AdhocActor actor, int folderId, bool dryRun);

    /// <summary>All or nothing: refused when any task is missing or outside the caller's leader scope.</summary>
    Task<AdhocTasksMoveResult> MoveTasks(AdhocActor actor, AdhocTasksMoveModel model);

    /// <summary>True for a live folder.</summary>
    Task<bool> Exists(int folderId);

    /// <summary>The folder's path joined with " › "; null for null or a removed folder.</summary>
    Task<string?> PathOf(int? folderId);

    /// <summary>The path of every live folder, from one query (index rows).</summary>
    Task<IReadOnlyDictionary<int, string>> Paths();

    /// <summary>The folder and its live descendants; empty for a removed folder.</summary>
    Task<IReadOnlyList<int>> SubtreeIds(int folderId);
}
