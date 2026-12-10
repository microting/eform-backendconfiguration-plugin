#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Microting.Settings.V1;

namespace BackendConfiguration.Pn.Services.GrpcServices;

/// <summary>
/// Per-worker notification preferences, stored server-side per (caller's SDK site, app id) in
/// UserNotificationPreferences (WS-T contract S1, S2, S7). A worker without a row gets
/// <see cref="UserNotificationPreferenceDefaults"/>. Quiet-hour minutes are tenant wall clock.
/// The row is upserted: the unique (SdkSiteId, AppId) index also covers removed rows, so a removed
/// row is revived, never re-created. Fields 1-3 of SetUserPrefsRequest are accepted and ignored.
/// </summary>
public partial class SettingsGrpcService
{
    public const string InvalidQuietHours = "invalid_quiet_hours";

    private const int MinutesPerDay = 24 * 60;

    /// <summary>The categories the app shows, in display order. Only the Adhoc app has any today.</summary>
    private static IReadOnlyList<NotificationCategory> CategoriesFor(string appId) =>
        appId == DeviceAppIds.Adhoc
            ?
            [
                NotificationCategory.TaskAssigned, NotificationCategory.TaskCommented,
                NotificationCategory.TaskCompleted, NotificationCategory.TaskOverdue,
            ]
            : [];

    public override async Task<UserPrefs> GetUserPrefs(GetUserPrefsRequest request, ServerCallContext context)
    {
        var sdkSiteId = await ResolveSdkSiteIdAsync().ConfigureAwait(false);
        var appId = RequireNonEmpty(request.AppId, "app_id");

        var row = await dbContext.UserNotificationPreferences.AsNoTracking()
                      .FirstOrDefaultAsync(p => p.SdkSiteId == sdkSiteId && p.AppId == appId
                                                && p.WorkflowState != Constants.WorkflowStates.Removed)
                      .ConfigureAwait(false)
                  ?? UserNotificationPreferenceDefaults.ForSite(sdkSiteId, appId);

        return new UserPrefs { AppPrefs = ToProto(row, appId) };
    }

    public override async Task<SetUserPrefsResponse> SetUserPrefs(SetUserPrefsRequest request,
        ServerCallContext context)
    {
        var sdkSiteId = await ResolveSdkSiteIdAsync().ConfigureAwait(false);
        // An older app sends only fields 1-3 (and no app_id): accepted, nothing is written.
        var prefs = request.AppPrefs;
        if (prefs == null)
        {
            return new SetUserPrefsResponse();
        }

        var appId = RequireNonEmpty(request.AppId, "app_id");

        if (prefs.QuietHours is { } quiet && (!IsMinuteOfDay(quiet.StartMinutes) || !IsMinuteOfDay(quiet.EndMinutes)))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, InvalidQuietHours));
        }

        await UpsertRetryingOnceAsync(() => UpsertUserPrefsAsync(sdkSiteId, appId, prefs)).ConfigureAwait(false);
        return new SetUserPrefsResponse();
    }

    private static bool IsMinuteOfDay(int minutes) => minutes is >= 0 and < MinutesPerDay;

    private async Task UpsertUserPrefsAsync(int sdkSiteId, string appId, AppPrefs prefs)
    {
        // No WorkflowState filter: a removed row is revived (the unique index covers it).
        var row = await dbContext.UserNotificationPreferences
            .FirstOrDefaultAsync(p => p.SdkSiteId == sdkSiteId && p.AppId == appId)
            .ConfigureAwait(false);
        if (row == null)
        {
            row = UserNotificationPreferenceDefaults.ForSite(sdkSiteId, appId);
            Apply(row, prefs, appId);
            await row.Create(dbContext).ConfigureAwait(false);
            return;
        }

        var changed = Apply(row, prefs, appId);
        if (row.WorkflowState == Constants.WorkflowStates.Removed)
        {
            row.WorkflowState = Constants.WorkflowStates.Created;
            changed = true;
        }

        if (changed)
        {
            await row.Update(dbContext).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Copies <paramref name="prefs"/> onto <paramref name="row"/>: the listed categories that apply to the app (a
    /// missing one keeps its value, one that does not apply is ignored), and the quiet hours and the location switch
    /// when sent. True when anything changed.
    /// </summary>
    private static bool Apply(UserNotificationPreference row, AppPrefs prefs, string appId)
    {
        var before = Snapshot(row);
        var applies = CategoriesFor(appId);
        foreach (var pref in prefs.Categories.Where(c => applies.Contains(c.Category)))
        {
            switch (pref.Category)
            {
                case NotificationCategory.TaskAssigned: row.NewTaskEnabled = pref.Enabled; break;
                case NotificationCategory.TaskCommented: row.CommentEnabled = pref.Enabled; break;
                case NotificationCategory.TaskCompleted: row.CompletedEnabled = pref.Enabled; break;
                case NotificationCategory.TaskOverdue: row.OverdueEnabled = pref.Enabled; break;
            }
        }

        if (prefs.QuietHours is { } quiet)
        {
            row.QuietHoursEnabled = quiet.Enabled;
            row.QuietStartMinutes = quiet.StartMinutes;
            row.QuietEndMinutes = quiet.EndMinutes;
        }

        if (prefs.HasLocationOnCompletion)
        {
            row.GpsOnCompletion = prefs.LocationOnCompletion;
        }
        return Snapshot(row) != before;
    }

    private static (bool, int, int, bool, bool, bool, bool, bool) Snapshot(UserNotificationPreference row) =>
        (row.QuietHoursEnabled, row.QuietStartMinutes, row.QuietEndMinutes, row.NewTaskEnabled, row.CommentEnabled,
            row.CompletedEnabled, row.OverdueEnabled, row.GpsOnCompletion);

    private static AppPrefs ToProto(UserNotificationPreference row, string appId)
    {
        var prefs = new AppPrefs
        {
            QuietHours = new QuietHours
            {
                Enabled = row.QuietHoursEnabled,
                StartMinutes = row.QuietStartMinutes,
                EndMinutes = row.QuietEndMinutes,
            },
            LocationOnCompletion = row.GpsOnCompletion,
        };
        prefs.Categories.AddRange(CategoriesFor(appId).Select(category => new NotificationCategoryPref
        {
            Category = category,
            Enabled = (AdhocNotificationCategory)(int)category switch
            {
                AdhocNotificationCategory.NewTask => row.NewTaskEnabled,
                AdhocNotificationCategory.Comment => row.CommentEnabled,
                AdhocNotificationCategory.Completed => row.CompletedEnabled,
                _ => row.OverdueEnabled,
            },
        }));
        return prefs;
    }
}
