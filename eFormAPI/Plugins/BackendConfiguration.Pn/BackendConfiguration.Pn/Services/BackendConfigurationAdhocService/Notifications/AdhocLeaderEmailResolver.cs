#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;

using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using static Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates;

/// <summary>Where a leader without the Adhoc app hears about a submitted task (§15, phase 4).</summary>
public interface IAdhocLeaderEmailResolver
{
    /// <summary>
    /// The worker's address on <paramref name="siteId"/> (null when empty, not an address, or the synthetic phone-only
    /// address, O-5), the web user with that address (null when none), and that user's e-mail mode (the default when
    /// the user or their row is missing).
    /// </summary>
    Task<(string? Email, int? UserId, AdhocEmailMode Mode)> ResolveAsync(int siteId);
}

/// <summary>
/// SDK Sites → SiteWorkers → Workers.Email, then the eForm login with that address (the inverse of the actor resolver's
/// login → sites mapping), then its UserNotificationPreferences row.
/// </summary>
public sealed class AdhocLeaderEmailResolver(
    IEFormCoreService coreHelper,
    BaseDbContext baseDbContext,
    BackendConfigurationPnDbContext db) : IAdhocLeaderEmailResolver
{
    public async Task<(string? Email, int? UserId, AdhocEmailMode Mode)> ResolveAsync(int siteId)
    {
        var email = await WorkerEmailAsync(siteId);
        if (email == null)
        {
            return (null, null, UserNotificationPreferenceDefaults.EmailMode);
        }

        var normalized = email.ToUpperInvariant();
        var userId = await baseDbContext.Users.AsNoTracking()
            .Where(u => u.NormalizedEmail == normalized)
            .OrderBy(u => u.Id)
            .Select(u => (int?)u.Id)
            .FirstOrDefaultAsync();
        if (userId == null)
        {
            return (email, null, UserNotificationPreferenceDefaults.EmailMode);
        }

        var mode = await db.UserNotificationPreferences.AsNoTracking()
            .Where(p => p.EformUserId == userId && p.WorkflowState != Removed)
            .Select(p => (AdhocEmailMode?)p.EmailMode)
            .FirstOrDefaultAsync();
        return (email, userId, mode ?? UserNotificationPreferenceDefaults.EmailMode);
    }

    private async Task<string?> WorkerEmailAsync(int siteId)
    {
        var core = await coreHelper.GetCore();
        if (core == null)
        {
            return null;
        }

        await using var sdk = core.DbContextHelper.GetDbContext();
        var raw = await (from sw in sdk.SiteWorkers.AsNoTracking()
                join worker in sdk.Workers.AsNoTracking() on sw.WorkerId equals worker.Id
                where sw.SiteId == siteId && sw.WorkflowState != Removed && worker.WorkflowState != Removed
                orderby worker.Id
                select worker.Email)
            .FirstOrDefaultAsync();
        var email = WorkerEmailSanitizer.Clean(raw);
        return string.IsNullOrEmpty(email) || !email.Contains('@') || PhoneOnlyLogin.IsSynthetic(email) ? null : email;
    }
}
