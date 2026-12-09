#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Access;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using WorkerTagMembership;

/// <summary>
/// <see cref="IAdhocRuleEvaluator"/> with one plugin query (the rule and its live groups) and, for a group-scoped
/// rule, one property-scoped membership lookup (Q9: membership is checked, D-12: on the task's property).
/// </summary>
public sealed class AdhocRuleEvaluator(BackendConfigurationPnDbContext db, IWorkerTagMembershipService tags)
    : IAdhocRuleEvaluator
{
    public async Task<bool> IsLockedAsync(AdhocAccess access, int propertyId, CancellationToken ct = default)
    {
        if (access.RoleOn(propertyId) >= AdhocRole.Leader)
        {
            return false;
        }

        var removed = Constants.WorkflowStates.Removed;
        var rule = await db.AdhocRules.AsNoTracking()
            .Where(r => r.Key == AdhocRuleKeys.SubmitOnly && r.WorkflowState != removed && r.Enabled)
            .Select(r => new
            {
                r.AppliesToAll,
                GroupIds = db.AdhocRuleGroups
                    .Where(g => g.AdhocRuleId == r.Id && g.WorkflowState != removed)
                    .Select(g => g.WorkerTagId)
                    .ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (rule == null)
        {
            return false;
        }

        if (rule.AppliesToAll)
        {
            return true;
        }

        if (rule.GroupIds.Count == 0 || access.Actor.SiteIds.Count == 0)
        {
            return false;
        }

        var members = await tags.GetLiveMemberSiteIdsOnPropertyAsync(rule.GroupIds, propertyId, ct);
        return access.Actor.SiteIds.Any(members.Contains);
    }
}
