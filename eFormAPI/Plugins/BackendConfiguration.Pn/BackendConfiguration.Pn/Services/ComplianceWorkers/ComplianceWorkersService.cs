#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using BackendConfigurationLocalizationService;
using ComplianceRoleRights;
using ComplianceTemplates;
using Infrastructure.Models;
using Infrastructure.Models.AssignmentWorker;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere" (R9). Every save goes through the same shared calls the old page uses
/// (CreateDeviceUser / UpdateDeviceUser, then the property assignment), and only then writes the worker's
/// <see cref="WorkerProfile"/>: so the SDK worker, the time-planning site and the start-up sync see exactly what an old
/// page save would write. A legacy worker gets a profile (and initials) on its first save in this view. While the
/// Rolle-rettigheder switch is on, a save that changes the role runs the role standards sync for the worker (R17b);
/// without <paramref name="standards"/> (older tests) it does not.
/// </summary>
public sealed class ComplianceWorkersService(
    IBackendConfigurationAssignmentWorkerService workers,
    BackendConfigurationPnDbContext db,
    IEFormCoreService coreHelper,
    IUserService userService,
    IBackendConfigurationLocalizationService localization,
    ComplianceRoleStandardsSync? standards = null,
    BaseDbContext? baseDbContext = null)
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;
    private const string DefaultLanguageCode = "da";
    private const int InitialsAttempts = 3;
    private const string DefaultRoleKey = "employee";

    public async Task<OperationDataResult<WorkerListModel>> IndexAsync(WorkerListRequest request,
        CancellationToken ct = default)
    {
        var active = await DeviceUsersAsync(resigned: false).ConfigureAwait(false);
        var resigned = await DeviceUsersAsync(resigned: true).ConfigureAwait(false);
        var showResigned = string.Equals(request.Tab, "resigned", StringComparison.OrdinalIgnoreCase);
        var shown = showResigned ? resigned : active;

        var siteIds = shown.Select(x => x.SiteId).ToList();
        var profiles = await db.WorkerProfiles.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && siteIds.Contains(x.SiteId))
            .ToDictionaryAsync(x => x.SiteId, ct).ConfigureAwait(false);
        var roles = await db.WorkerRoles.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var propertyIds = shown.SelectMany(x => x.PropertyIds).Distinct().ToList();
        var properties = await db.Properties.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => new WorkerPropertyRefModel { Id = x.Id, Name = x.Name, City = x.City },
                ct).ConfigureAwait(false);
        var tagIds = shown.SelectMany(x => x.Tags).Distinct().ToList();
        var sdkDbContext = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        var tags = await sdkDbContext.Tags.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && tagIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);

        // "n af 6 · standard" (MED-fnstd): only while the Rolle-rettigheder switch is on, as Opsætning.
        var roleRights = await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false);
        var choices = roleRights
            ? await WorkerFunctionChoiceStore.LiveAsync(db, siteIds, ct).ConfigureAwait(false)
            : [];
        var avatars = await AvatarUrlsAsync(shown, ct).ConfigureAwait(false);

        var rows = shown.Select(user =>
        {
            var profile = profiles.GetValueOrDefault(user.SiteId);
            var role = profile?.RoleId is { } roleId ? roles.GetValueOrDefault(roleId) : null;
            var row = Row(user, profile, role, properties, tags);
            row.FollowsRoleStandard = roleRights && RoleStandards.For(role?.Key) is { } standard
                && WorkerFunctionWriter.OwnChoices(user, standard, choices.GetValueOrDefault(user.SiteId)).Count == 0;
            row.AvatarUrl = avatars.GetValueOrDefault(EmailKey(user.WorkerEmail));
            return row;
        });
        var search = request.Search?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            rows = rows.Where(x => Matches(x, search));
        }

        if (request.RoleId != null)
        {
            rows = rows.Where(x => x.RoleId == request.RoleId);
        }

        if (request.TagId != null)
        {
            rows = rows.Where(x => x.Tags.Any(t => t.Id == request.TagId));
        }

        if (request.PropertyId != null)
        {
            rows = rows.Where(x => x.Properties.Any(p => p.Id == request.PropertyId));
        }

        if (!string.IsNullOrWhiteSpace(request.LanguageCode))
        {
            var languageCode = request.LanguageCode.Trim();
            rows = rows.Where(x => string.Equals(x.LanguageCode, languageCode, StringComparison.OrdinalIgnoreCase));
        }

        return new OperationDataResult<WorkerListModel>(true, new WorkerListModel
        {
            Rows = rows.OrderBy(x => x.FirstName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.LastName, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.SiteId).ToList(),
            ActiveCount = active.Count,
            ResignedCount = resigned.Count
        });
    }

    public async Task<OperationDataResult<List<WorkerRoleModel>>> RolesAsync(CancellationToken ct = default) =>
        new(true, await db.WorkerRoles.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => new WorkerRoleModel
            {
                Id = x.Id, Key = x.Key, Name = x.Name, SortOrder = x.SortOrder, IsLeader = x.IsLeader
            })
            .ToListAsync(ct).ConfigureAwait(false));

    /// <summary>Opret: CreateDeviceUser, then the shared assign service (R13), then the profile with initials.</summary>
    public async Task<OperationDataResult<WorkerSaveResultModel>> CreateAsync(WorkerSaveModel model,
        CancellationToken ct = default)
    {
        await ValidateSaveAsync(model, siteId: null, await DeviceUsersAsync(resigned: false).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        // No role chosen: Medarbejder, the seeded default.
        model.RoleId ??= await db.WorkerRoles.Where(x => x.Key == DefaultRoleKey && x.WorkflowState != Removed)
            .Select(x => (int?)x.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var created = await workers.CreateDeviceUser(new DeviceUserModel
        {
            UserFirstName = model.FirstName!.Trim(),
            UserLastName = model.LastName!.Trim(),
            EmployeeNo = model.EmployeeNo?.Trim() ?? "",
            PhoneNumber = model.PhoneNumber?.Trim(),
            WorkerEmail = model.Email?.Trim(),
            LanguageCode = string.IsNullOrWhiteSpace(model.LanguageCode) ? DefaultLanguageCode : model.LanguageCode,
            Tags = model.TagIds ?? [],
            PinCode = "",
            TimeRegistrationEnabled = false,
            TaskManagementEnabled = false
        }).ConfigureAwait(false);
        if (!created.Success)
        {
            return new OperationDataResult<WorkerSaveResultModel>(false, created.Message);
        }

        var siteId = created.Model;
        // The shared assign service (R13): live checks, and the rows removed again when the deploy fails.
        var assigned = await workers.Assign(new PropertyAssignWorkersModel
        {
            SiteId = siteId,
            Assignments = Assignments(model.PropertyIds!)
        }).ConfigureAwait(false);
        if (!assigned.Success)
        {
            return new OperationDataResult<WorkerSaveResultModel>(false, assigned.Message);
        }

        // Opret is not under R10's worker lock: the standards sync takes it.
        var (profile, notes) = await SaveProfileWithRoleAsync(siteId, model.FirstName, model.LastName, model,
            holdsLock: false, ct).ConfigureAwait(false);
        return WithNotes(Saved(siteId, profile, model, hireDateMissing: false), notes);
    }

    /// <summary>
    /// N6 "Timeregistrering = Ja": time registration on for a worker Opret just created, through the old page's save
    /// (UpdateDeviceUser), which also gives the worker its TimePlanning site.
    /// </summary>
    internal async Task<OperationResult> EnableTimeRegistrationAsync(int siteId)
    {
        var current = await CurrentAsync(siteId, resigned: false).ConfigureAwait(false);
        current.TimeRegistrationEnabled = true;
        return await workers.UpdateDeviceUser(current).ConfigureAwait(false);
    }

    /// <summary>Redigér: the worker's current model with the view's fields laid over it, so nothing else changes.</summary>
    public async Task<OperationDataResult<WorkerSaveResultModel>> UpdateAsync(int siteId, WorkerSaveModel model,
        CancellationToken ct = default)
    {
        var activeUsers = await DeviceUsersAsync(resigned: false).ConfigureAwait(false);
        var current = Find(activeUsers, siteId);
        await ValidateSaveAsync(model, siteId, activeUsers, ct).ConfigureAwait(false);
        current.UserFirstName = model.FirstName!.Trim();
        current.UserLastName = model.LastName!.Trim();
        current.EmployeeNo = model.EmployeeNo?.Trim() ?? "";
        current.PhoneNumber = model.PhoneNumber?.Trim();
        current.WorkerEmail = model.Email?.Trim();
        if (!string.IsNullOrWhiteSpace(model.LanguageCode))
        {
            current.LanguageCode = model.LanguageCode;
        }

        current.Tags = model.TagIds ?? [];
        var updated = await workers.UpdateDeviceUser(current).ConfigureAwait(false);
        if (!updated.Success)
        {
            return new OperationDataResult<WorkerSaveResultModel>(false, updated.Message);
        }

        var assigned = await workers.Update(new PropertyAssignWorkersModel
        {
            SiteId = siteId,
            Assignments = Assignments(model.PropertyIds!),
            TimeRegistrationEnabled = current.TimeRegistrationEnabled == true,
            TaskManagementEnabled = current.TaskManagementEnabled == true
        }).ConfigureAwait(false);
        if (!assigned.Success)
        {
            return new OperationDataResult<WorkerSaveResultModel>(false, assigned.Message);
        }

        // Redigér runs under R10's worker lock (ComplianceWorkerCoverageService.UpdateAsync).
        var (profile, notes) = await SaveProfileWithRoleAsync(siteId, current.UserFirstName, current.UserLastName,
            model, holdsLock: true, ct).ConfigureAwait(false);
        return WithNotes(Saved(siteId, profile, model, hireDateMissing: model.HireDate == null), notes);
    }

    /// <summary>
    /// The profile save of Opret and Redigér. With R17b's sync the role and the role standard's functions are saved
    /// together (<see cref="ComplianceRoleStandardsSync.SaveRoleAsync"/>).
    /// </summary>
    private async Task<(WorkerProfile Profile, List<string> Notes)> SaveProfileWithRoleAsync(int siteId,
        string? firstName, string? lastName, WorkerSaveModel model, bool holdsLock, CancellationToken ct)
    {
        Task<WorkerProfile> Save() => SaveProfileAsync(siteId, firstName, lastName, p => ApplySaveFields(p, model), ct);
        return standards == null
            ? (await Save().ConfigureAwait(false), [])
            : await standards.SaveRoleAsync(siteId, model.RoleId, Save, holdsLock, ct).ConfigureAwait(false);
    }

    private static OperationDataResult<WorkerSaveResultModel> WithNotes(OperationDataResult<WorkerSaveResultModel> saved,
        List<string> notes)
    {
        saved.Model.Warnings.AddRange(notes);
        return saved;
    }

    /// <summary>
    /// Ophør: through UpdateDeviceUser (it writes the SDK worker and the time-planning site alike, so the start-up sync
    /// keeps it), with the groups cleared; the reason is stored only once that save succeeded.
    /// </summary>
    public async Task<OperationResult> ResignAsync(int siteId, WorkerResignModel model, CancellationToken ct = default)
    {
        var current = await CurrentAsync(siteId, resigned: false).ConfigureAwait(false);
        var errors = WorkerValidation.Resign(model);
        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }

        current.Resigned = true;
        current.ResignedAtDate = model.ResignedAt!.Value.ToDateTime(TimeOnly.MinValue);
        current.Tags = [];
        var updated = await workers.UpdateDeviceUser(current).ConfigureAwait(false);
        if (!updated.Success)
        {
            return updated;
        }

        await SaveProfileAsync(siteId, current.UserFirstName, current.UserLastName, p =>
        {
            p.ResignReason = model.Reason;
            p.ResignReasonText = model.Reason == (short)WorkerResignReason.Other ? model.ReasonText!.Trim() : null;
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>Genansæt: the resigned worker active again, its reason cleared. Groups and properties stay as they are.</summary>
    public async Task<OperationResult> RehireAsync(int siteId, CancellationToken ct = default)
    {
        var current = await CurrentAsync(siteId, resigned: true).ConfigureAwait(false);
        current.Resigned = false;
        // As an active worker's model from the old page carries it: the shared save then stores no date on the time-planning site.
        current.ResignedAtDate = DateTime.MinValue;
        var updated = await workers.UpdateDeviceUser(current).ConfigureAwait(false);
        if (!updated.Success)
        {
            return updated;
        }

        await SaveProfileAsync(siteId, current.UserFirstName, current.UserLastName, p =>
        {
            p.ResignReason = null;
            p.ResignReasonText = null;
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    private async Task<List<DeviceUserModel>> DeviceUsersAsync(bool resigned)
    {
        var result = await workers.IndexDeviceUser(new PropertyWorkersFiltrationModel
        {
            ShowResigned = resigned, PropertyIds = [], TagIds = [], RefreshAppVersions = false
        }).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        return result.Model;
    }

    /// <summary>An active worker of the view, or ComplianceWorkerNotFound (the photo, N7).</summary>
    internal Task<DeviceUserModel> ActiveWorkerAsync(int siteId) => CurrentAsync(siteId, resigned: false);

    private async Task<DeviceUserModel> CurrentAsync(int siteId, bool resigned) =>
        Find(await DeviceUsersAsync(resigned).ConfigureAwait(false), siteId);

    private static DeviceUserModel Find(List<DeviceUserModel> users, int siteId) =>
        users.FirstOrDefault(x => x.SiteId == siteId)
        ?? throw ComplianceRequestException.NotFound(ComplianceWorkerErrors.NotFound);

    /// <summary>Opret when <paramref name="siteId"/> is null, else Redigér of that worker.</summary>
    internal async Task ValidateSaveAsync(WorkerSaveModel model, int? siteId, List<DeviceUserModel> activeUsers,
        CancellationToken ct)
    {
        var errors = WorkerValidation.Save(model, isCreate: siteId == null);
        if (model.RoleId is { } roleId
            && !await db.WorkerRoles.AnyAsync(x => x.Id == roleId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            errors.Add(ComplianceWorkerErrors.RoleNotFound);
        }

        var propertyIds = (model.PropertyIds ?? []).Distinct().ToList();
        if (propertyIds.Count > 0 && await db.Properties
                .CountAsync(x => x.WorkflowState != Removed && propertyIds.Contains(x.Id), ct)
                .ConfigureAwait(false) != propertyIds.Count)
        {
            errors.Add(ComplianceWorkerErrors.PropertyNotFound);
        }

        // "Lønnr." is unique among active workers (the shared save already refuses a phone another worker uses).
        var employeeNo = model.EmployeeNo?.Trim();
        if (!string.IsNullOrEmpty(employeeNo)
            && activeUsers.Any(x => x.SiteId != siteId && string.Equals(x.EmployeeNo?.Trim(), employeeNo, StringComparison.Ordinal)))
        {
            errors.Add(ComplianceWorkerErrors.EmployeeNoInUse);
        }

        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }
    }

    /// <summary>
    /// Creates or updates the worker's profile (one per site, a removed one included: SiteId is unique). New initials
    /// only when it has none; the unique index on Initials settles a race with a parallel save, which then retries.
    /// </summary>
    internal async Task<WorkerProfile> SaveProfileAsync(int siteId, string? firstName, string? lastName,
        Action<WorkerProfile> apply, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var profile = await db.WorkerProfiles.SingleOrDefaultAsync(x => x.SiteId == siteId, ct)
                .ConfigureAwait(false);
            var isNew = profile == null;
            profile ??= new WorkerProfile { SiteId = siteId, CreatedByUserId = userService.UserId };
            apply(profile);
            profile.UpdatedByUserId = userService.UserId;
            if (string.IsNullOrEmpty(profile.Initials))
            {
                var taken = WorkerInitials.TakenSet(await db.WorkerProfiles.AsNoTracking()
                    .Where(x => x.Initials != null).Select(x => x.Initials).ToListAsync(ct).ConfigureAwait(false));
                profile.Initials = WorkerInitials.Next(firstName, lastName, taken)
                                   ?? throw ComplianceRequestException.Conflict(ComplianceWorkerErrors.InitialsExhausted);
            }

            try
            {
                if (isNew)
                {
                    await profile.Create(db).ConfigureAwait(false);
                }
                else
                {
                    if (profile.WorkflowState == Removed)
                    {
                        profile.WorkflowState = Created;
                    }

                    await profile.Update(db).ConfigureAwait(false);
                }

                return profile;
            }
            catch (DbUpdateException) when (attempt < InitialsAttempts)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private OperationDataResult<WorkerSaveResultModel> Saved(int siteId, WorkerProfile profile, WorkerSaveModel model,
        bool hireDateMissing)
    {
        var warnings = new List<string>();
        if (hireDateMissing)
        {
            warnings.Add(localization.GetString(ComplianceWorkerErrors.HireDateMissing));
        }

        if (model.TagIds is not { Count: > 0 })
        {
            warnings.Add(localization.GetString(ComplianceWorkerErrors.NoGroup));
        }

        return new OperationDataResult<WorkerSaveResultModel>(true,
            new WorkerSaveResultModel { SiteId = siteId, Initials = profile.Initials, Warnings = warnings });
    }

    private static void ApplySaveFields(WorkerProfile profile, WorkerSaveModel model)
    {
        profile.RoleId = model.RoleId;
        profile.HireDate = model.HireDate;
        profile.ReferencePeriodMonths = model.ReferencePeriodMonths;
    }

    private static List<PropertyAssignmentWorkerModel> Assignments(IEnumerable<int> propertyIds) =>
        propertyIds.Distinct().Select(id => new PropertyAssignmentWorkerModel { PropertyId = id, IsChecked = true })
            .ToList();

    /// <summary>
    /// The avatar of each worker whose e-mail is a login (MED-avatar, as time planning's Planlægning): the login's profile
    /// picture, else its Gravatar. One read of the logins for the whole list; keyed by the lower-cased, trimmed e-mail.
    /// A worker without a login has none, and the client shows the default Gravatar.
    /// </summary>
    private async Task<Dictionary<string, string>> AvatarUrlsAsync(IEnumerable<DeviceUserModel> users,
        CancellationToken ct)
    {
        var emails = users.Select(x => EmailKey(x.WorkerEmail)).Where(x => x != "").Distinct().ToList();
        if (baseDbContext == null || emails.Count == 0)
        {
            return [];
        }

        var logins = await baseDbContext.Users.AsNoTracking()
            .Where(x => x.Email != null && emails.Contains(x.Email.ToLower()))
            .Select(x => new { x.Id, x.Email, x.ProfilePictureSnapshot, x.EmailSha256 })
            .ToListAsync(ct).ConfigureAwait(false);
        return logins.GroupBy(x => EmailKey(x.Email)).ToDictionary(g => g.Key, g =>
        {
            var login = g.OrderBy(x => x.Id).First();
            return login.ProfilePictureSnapshot != null
                ? $"api/images/login-page-images?fileName={login.ProfilePictureSnapshot}"
                : $"https://www.gravatar.com/avatar/{login.EmailSha256}?s=32&d=identicon";
        });
    }

    /// <summary>An e-mail as the avatars are keyed: trimmed and lower case.</summary>
    private static string EmailKey(string? email) => (email ?? "").Trim().ToLowerInvariant();

    private static WorkerListRow Row(DeviceUserModel user, WorkerProfile? profile, WorkerRole? role,
        Dictionary<int, WorkerPropertyRefModel> properties, Dictionary<int, string> tags) => new()
    {
        SiteId = user.SiteId,
        FirstName = user.UserFirstName ?? "",
        LastName = user.UserLastName ?? "",
        Initials = profile?.Initials,
        PhotoKey = profile?.PhotoKey,
        EmployeeNo = user.EmployeeNo ?? "",
        RoleId = profile?.RoleId,
        RoleName = role?.Name,
        Phone = user.PhoneNumber ?? "",
        Email = user.WorkerEmail ?? "",
        TimeRegistrationEnabled = user.TimeRegistrationEnabled == true,
        Tags = user.Tags.Where(tags.ContainsKey).Select(id => new WorkerRefModel { Id = id, Name = tags[id] })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
        Properties = user.PropertyIds.Distinct().Where(properties.ContainsKey).Select(id => properties[id])
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
        Functions = FunctionsOf(user),
        LanguageCode = string.IsNullOrEmpty(user.LanguageCode) ? DefaultLanguageCode : user.LanguageCode,
        HireDate = profile?.HireDate,
        HireDateMissing = profile?.HireDate == null,
        ReferencePeriodMonths = profile?.ReferencePeriodMonths,
        ResignedAt = user.Resigned && user.ResignedAtDate != DateTime.MinValue
            ? DateOnly.FromDateTime(user.ResignedAtDate)
            : null,
        ResignReason = user.Resigned ? profile?.ResignReason : null,
        ResignReasonText = user.Resigned ? profile?.ResignReasonText : null
    };

    /// <summary>The apps the worker has access to, in the order of the "Funktioner" icons.</summary>
    internal static List<string> FunctionsOf(DeviceUserModel user) => new (string Name, AppInstallModel? App)[]
        {
            (WorkerListFunctions.Compliance, user.ComplianceApp), (WorkerListFunctions.Adhoc, user.AdHocApp),
            (WorkerListFunctions.Archive, user.ArchiveApp), (WorkerListFunctions.Halebid, user.HalebidApp),
            (WorkerListFunctions.Chemical, user.ChemistryApp), (WorkerListFunctions.TimeRegistration, user.TimeApp)
        }
        .Where(x => x.App?.HasAccess == true).Select(x => x.Name).ToList();

    private static bool Matches(WorkerListRow row, string search) =>
        new[] { $"{row.FirstName} {row.LastName}", row.Initials, row.EmployeeNo, row.Phone, row.Email }
            .Any(x => x?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true);
}
