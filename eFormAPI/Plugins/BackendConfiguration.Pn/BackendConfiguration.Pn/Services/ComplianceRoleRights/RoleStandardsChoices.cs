#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRoleRights;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ComplianceWorkers;
using Infrastructure.Models;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The role keys of workers, and storing their own choices from the flags as they are now (R17b). Callers read the
/// Rolle-rettigheder switch first: with it off, nothing here runs.
/// </summary>
internal static class RoleStandardsChoices
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The key of each site's live role (a live profile with a live role); sites without one are absent.</summary>
    public static async Task<Dictionary<int, string>> RoleKeysAsync(BackendConfigurationPnDbContext db,
        IReadOnlyCollection<int> siteIds, CancellationToken ct)
    {
        if (siteIds.Count == 0)
        {
            return [];
        }

        var ids = siteIds.Distinct().ToList();
        return await (from profile in db.WorkerProfiles.AsNoTracking()
                join role in db.WorkerRoles.AsNoTracking() on profile.RoleId equals role.Id
                where profile.WorkflowState != Removed && role.WorkflowState != Removed && ids.Contains(profile.SiteId)
                select new { profile.SiteId, role.Key })
            .ToDictionaryAsync(x => x.SiteId, x => x.Key, ct).ConfigureAwait(false);
    }

    /// <summary>The key of the site's live role, or null.</summary>
    public static async Task<string?> RoleKeyOfSiteAsync(BackendConfigurationPnDbContext db, int siteId,
        CancellationToken ct) =>
        (await RoleKeysAsync(db, [siteId], ct).ConfigureAwait(false)).GetValueOrDefault(siteId);

    /// <summary>The key of a live role by id, or null.</summary>
    public static Task<string?> RoleKeyAsync(BackendConfigurationPnDbContext db, int? roleId, CancellationToken ct) =>
        roleId == null
            ? Task.FromResult<string?>(null)
            : db.WorkerRoles.AsNoTracking().Where(x => x.Id == roleId && x.WorkflowState != Removed)
                .Select(x => (string?)x.Key).FirstOrDefaultAsync(ct);

    /// <summary>The writable flags of a worker as the matrix reads them.</summary>
    public static Dictionary<string, bool> Flags(DeviceUserModel user) =>
        WorkerFunctionNames.Writable.ToDictionary(fn => fn, fn => WorkerFunctionWriter.Value(user, fn));

    /// <summary>
    /// For each worker with a role standard: the functions whose flag differs from the standard become (or stay) own
    /// choices, the others follow the standard. A worker without a standard is left as is.
    /// </summary>
    public static async Task RecordAsync(BackendConfigurationPnDbContext db, IReadOnlyCollection<DeviceUserModel> users,
        int actorId, CancellationToken ct)
    {
        var keys = await RoleKeysAsync(db, users.Select(x => x.SiteId).ToList(), ct).ConfigureAwait(false);
        foreach (var user in users)
        {
            if (RoleStandards.For(keys.GetValueOrDefault(user.SiteId)) is { } standard)
            {
                await WorkerFunctionChoiceStore.RecordAsync(db, user.SiteId, Flags(user), standard, actorId, ct)
                    .ConfigureAwait(false);
            }
        }
    }
}
