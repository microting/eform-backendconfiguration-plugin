#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// Deletes a control that has not started: its task has no rounds, so the task is deleted and the link with it.
/// Shared by a run that leaves the control out and by "Nulstil" of its setup (E2).
/// </summary>
internal sealed class NotStartedControlDeleter(
    BackendConfigurationPnDbContext dbContext,
    ControlOrphanAdopter adopter,
    IBackendConfigurationTaskWizardService taskWizardService)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// Deletes the control's task and soft-deletes the link, marked <paramref name="change"/> and
    /// <paramref name="runId"/>. A link with no task id may be a crashed create whose task exists without the link
    /// pointing at it: that task is deleted with the link only when it is the one candidate and was made within ten
    /// minutes after the link, when the crashed create could have made it; a later task may be a customer's own and
    /// is never deleted. Otherwise the refusal is written on the link and thrown as
    /// <see cref="ControlChangeRefusedException"/>, and nothing is guessed. <paramref name="link"/> is tracked by the
    /// context; returns the deleted link.
    /// </summary>
    internal async Task<ControlTaskLink> DeleteAsync(ControlTaskLink link, int? runId, ControlChange change,
        CancellationToken ct)
    {
        var linkId = link.Id;
        var taskId = link.AreaRulePlanningId;
        if (taskId == 0)
        {
            var orphans = await adopter.OrphansAsync(link, [link.WrittenCheckListId], ct).ConfigureAwait(false);
            var ids = string.Join(", ", orphans.Select(x => x.Id));
            var refusal = orphans.Count switch
            {
                > 1 => ControlOrphanAdopter.SeveralCandidates(ids),
                1 when !ControlOrphanAdopter.MadeByTheCrashedCreate(link, orphans[0]) =>
                    ControlOrphanAdopter.NotDeletedMaybeHandMade(ids),
                _ => null
            };
            if (refusal != null)
            {
                link.PendingChange = refusal;
                link.LastRunId = runId;
                await link.Update(dbContext).ConfigureAwait(false);
                throw new ControlChangeRefusedException(refusal);
            }

            taskId = orphans.Count == 1 ? orphans[0].Id : 0;
        }

        if (taskId != 0 && await dbContext.AreaRulePlannings.AnyAsync(x => x.Id == taskId
                && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            var deleted = await taskWizardService.DeleteTaskDeferredRetraction(taskId).ConfigureAwait(false);
            if (!deleted.Success)
            {
                throw new ControlChangeRefusedException(deleted.Message);
            }

            link = await dbContext.ControlTaskLinks.FirstAsync(x => x.Id == linkId, ct).ConfigureAwait(false);
        }

        link.LastChange = change;
        link.LastRunId = runId;
        await link.Delete(dbContext).ConfigureAwait(false);
        return link;
    }
}
