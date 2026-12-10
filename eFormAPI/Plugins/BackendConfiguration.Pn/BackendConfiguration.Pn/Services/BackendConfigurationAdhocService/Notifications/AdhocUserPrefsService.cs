#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;

using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

public interface IAdhocUserPrefsService
{
    /// <summary>The calling web user's e-mail mode (the default when they have no row).</summary>
    Task<AdhocEmailMode> GetEmailModeAsync();

    /// <summary>Stores the calling web user's e-mail mode (upsert on their eForm user id, reviving a removed row).</summary>
    Task SetEmailModeAsync(AdhocEmailMode mode);
}

/// <summary>
/// A web user's own notification preferences (phase 4): only the e-mail mode for submitted tasks today, keyed on the
/// login (<see cref="IUserService.UserId"/>), so nobody reads or writes anyone else's.
/// </summary>
public sealed class AdhocUserPrefsService(BackendConfigurationPnDbContext db, IUserService userService)
    : IAdhocUserPrefsService
{
    public async Task<AdhocEmailMode> GetEmailModeAsync()
    {
        var userId = userService.UserId;
        var mode = await db.UserNotificationPreferences.AsNoTracking()
            .Where(p => p.EformUserId == userId && p.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(p => (AdhocEmailMode?)p.EmailMode)
            .FirstOrDefaultAsync();
        return mode ?? UserNotificationPreferenceDefaults.EmailMode;
    }

    public async Task SetEmailModeAsync(AdhocEmailMode mode)
    {
        var userId = userService.UserId;
        // No WorkflowState filter: the unique EformUserId index covers removed rows, so one is revived.
        var row = await db.UserNotificationPreferences.FirstOrDefaultAsync(p => p.EformUserId == userId);
        if (row == null)
        {
            row = UserNotificationPreferenceDefaults.ForUser(userId);
            row.EmailMode = mode;
            row.CreatedByUserId = userId;
            row.UpdatedByUserId = userId;
            await row.Create(db);
            return;
        }

        if (row.EmailMode == mode && row.WorkflowState != Constants.WorkflowStates.Removed)
        {
            return;
        }

        row.EmailMode = mode;
        row.WorkflowState = Constants.WorkflowStates.Created;
        row.UpdatedByUserId = userId;
        await row.Update(db);
    }
}
