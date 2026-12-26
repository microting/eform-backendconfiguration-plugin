#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Folders;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// <see cref="IAdhocFolderService"/> as registered in DI: moving tasks, and deleting a folder (which moves its tasks
/// to "Uden mappe"), send an adhoc live hint for the moved tasks. Folder moves do not change who sees a task, so there
/// is no before-audience. Every interface method is listed in <see cref="SignalledMethods"/> or
/// <see cref="NotSignalledMethods"/> (AdhocWriteSignalGuardTests).
/// </summary>
public sealed class SignallingAdhocFolderService(
    AdhocFolderService inner,
    IAdhocChangeSignal signal,
    BackendConfigurationPnDbContext db) : IAdhocFolderService
{
    internal static readonly IReadOnlySet<string> SignalledMethods = new HashSet<string>
    {
        nameof(MoveTasks), nameof(Delete),
    };

    internal static readonly IReadOnlySet<string> NotSignalledMethods = new HashSet<string>
    {
        // Reads.
        nameof(GetTree), nameof(GetSummary), nameof(Exists), nameof(PathOf), nameof(Paths), nameof(SubtreeIds),
        // The folder tree itself is reloaded with the next tree fetch; no task changes.
        nameof(Create), nameof(Rename), nameof(Move),
    };

    public async Task<AdhocTasksMoveResult> MoveTasks(AdhocActor actor, AdhocTasksMoveModel model)
    {
        List<int> taskIds = [..model.TaskIds];
        await signal.BeforeAsync([]);
        var result = await inner.MoveTasks(actor, model);
        signal.Changed(taskIds);
        await signal.FlushAsync();
        return result;
    }

    public async Task<AdhocFolderDeleteResult> Delete(AdhocActor actor, int folderId, bool dryRun)
    {
        if (dryRun)
        {
            return await inner.Delete(actor, folderId, dryRun);
        }

        await signal.BeforeAsync([]);
        var subtree = (await inner.SubtreeIds(folderId)).ToList();
        var removed = Constants.WorkflowStates.Removed;
        var taskIds = await db.AdhocTasks.AsNoTracking()
            .Where(t => t.FolderId != null && subtree.Contains(t.FolderId.Value) && t.WorkflowState != removed)
            .Select(t => t.Id)
            .ToListAsync();
        var result = await inner.Delete(actor, folderId, dryRun);
        signal.Changed(taskIds);
        await signal.FlushAsync();
        return result;
    }

    public Task<List<AdhocFolderModel>> GetTree(AdhocActor actor) => inner.GetTree(actor);

    public Task<AdhocFolderSummaryModel> GetSummary(AdhocActor actor) => inner.GetSummary(actor);

    public Task<AdhocFolderModel> Create(AdhocActor actor, AdhocFolderCreateModel model) => inner.Create(actor, model);

    public Task<AdhocFolderModel> Rename(AdhocActor actor, int folderId, AdhocFolderRenameModel model) =>
        inner.Rename(actor, folderId, model);

    public Task Move(AdhocActor actor, int folderId, AdhocFolderMoveModel model) => inner.Move(actor, folderId, model);

    public Task<bool> Exists(int folderId) => inner.Exists(folderId);

    public Task<string?> PathOf(int? folderId) => inner.PathOf(folderId);

    public Task<IReadOnlyDictionary<int, string>> Paths() => inner.Paths();

    public Task<IReadOnlyList<int>> SubtreeIds(int folderId) => inner.SubtreeIds(folderId);
}
