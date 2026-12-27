#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models;
using BackendConfiguration.Pn.Infrastructure.Models.AssignmentWorker;
using BackendConfiguration.Pn.Services.ArchiveAccess;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.Leder;
using eFormCore;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.eFormCaseTemplateBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Permissions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Sentry;

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

public static class BackendConfigurationAssignmentWorkerServiceHelper
{
    private static async Task<int> GetOrCreateSecurityGroupId(BaseDbContext baseDbContext, string groupName,
        TimePlanningPnDbContext? timePlanningDbContext = null,
        BackendConfigurationPnDbContext? backendConfigurationDbContext = null)
    {
        var groupId = await baseDbContext.SecurityGroups
            .Where(x => x.Name == groupName)
            .Select(x => x.Id)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (groupId == 0)
        {
            var redirectLink = groupName switch
            {
                "Kun tid" => "/plugins/time-planning-pn/planning",
                "Kun arkiv" => "/plugins/backend-configuration-pn/files",
                _ => ""
            };
            var securityGroup = new SecurityGroup { Name = groupName, RedirectLink = redirectLink };
            baseDbContext.SecurityGroups.Add(securityGroup);
            await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
            groupId = securityGroup.Id;

            // Set plugin permissions for the new security group, matching what deploy_and_configure.py does
            if (timePlanningDbContext != null)
            {
                await EnsurePluginGroupPermissions(timePlanningDbContext, groupId, new[]
                {
                    "time_planning_plugin_access",
                    "time_planning_flex_get",
                    "time_planning_working_hours_get"
                }).ConfigureAwait(false);
            }

            if (backendConfigurationDbContext != null)
            {
                var enabledClaims = groupName switch
                {
                    "Kun tid" => new[]
                    {
                        "backend_configuration_plugin_access",
                        "properties_get",
                        "document_management_enable",
                        "task_management_enable",
                        "time_registration_enable"
                    },
                    "Kun arkiv" => new[]
                    {
                        "backend_configuration_plugin_access",
                        "properties_get",
                        "document_management_enable"
                    },
                    _ => Array.Empty<string>()
                };
                if (enabledClaims.Length > 0)
                {
                    await EnsurePluginGroupPermissions(backendConfigurationDbContext, groupId, enabledClaims)
                        .ConfigureAwait(false);
                }
            }

        }

        // Ensure core eform permissions exist for the group (idempotent, matching deploy_and_configure.py)
        var coreClaimsToEnable = groupName switch
        {
            "Kun tid" => new[] { "eforms_read_tags", "eforms_read", "cases_read", "case_read" },
            "Kun arkiv" => new[] { "eforms_read_tags", "eforms_read", "cases_read", "case_read" },
            _ => Array.Empty<string>()
        };
        if (coreClaimsToEnable.Length > 0)
        {
            await EnsureCoreGroupPermissions(baseDbContext, groupId, coreClaimsToEnable)
                .ConfigureAwait(false);
        }

        return groupId;
    }

    /// <summary>
    /// The permissionless group every user falls back to. It exists because a user
    /// in NO group is unrepresentable through account-management —
    /// <c>AdminService.Create</c> rejects a non-admin whose GroupId does not
    /// resolve, and the create-user modal marks the group required. It changes no
    /// enforcement: <c>ClaimsService.GetUserClaims</c> already returns an empty
    /// claim list for a user with no groups, so "none" and "no group" grant
    /// exactly the same access.
    ///
    /// Deliberately absent from every switch in
    /// <see cref="GetOrCreateSecurityGroupId"/>: falling through to the default arm
    /// is what gives it an empty RedirectLink and no permission rows at all.
    /// </summary>
    public const string NoPermissionsSecurityGroupName = "none";
    public const string EformAdminsSecurityGroupName = "eForm admins";

    /// <summary>
    /// The groups this plugin assigns to workers' logins: its own <c>none</c>,
    /// <c>Kun arkiv</c> and <c>Kun tid</c>, and core's default <c>eForm users</c>.
    /// </summary>
    private static readonly string[] PluginManagedSecurityGroupNames =
        [NoPermissionsSecurityGroupName, "eForm users", "Kun arkiv", "Kun tid"];

    /// <summary>
    /// The groups an existing account may hold for CreateDeviceUser to link a new
    /// worker to it. <c>eForm users</c> is excluded because it is also core's
    /// default group for office users; UpdateDeviceUser still maintains logins the
    /// plugin itself placed there.
    /// </summary>
    private static readonly string[] LinkableSecurityGroupNames =
        [NoPermissionsSecurityGroupName, "Kun arkiv", "Kun tid"];

    /// <summary>
    /// True when this plugin maintains <paramref name="login"/> for the worker
    /// linked to it: it keeps the account's name, locale, address and plugin
    /// groups in step with that worker. UpdateDeviceUser applies this rule. See
    /// <see cref="IsOutsideAdminAndOnlyInGroupsAsync"/> with
    /// <see cref="PluginManagedSecurityGroupNames"/>.
    /// </summary>
    private static Task<bool> IsPluginManagedLoginAsync(
        UserManager<EformUser> userManager, BaseDbContext baseDbContext, EformUser login)
        => IsOutsideAdminAndOnlyInGroupsAsync(userManager, baseDbContext, login, PluginManagedSecurityGroupNames);

    /// <summary>
    /// True when CreateDeviceUser may link a new worker to the existing account
    /// <paramref name="login"/>. See <see cref="IsOutsideAdminAndOnlyInGroupsAsync"/>
    /// with <see cref="LinkableSecurityGroupNames"/>.
    /// </summary>
    private static Task<bool> MayLinkNewWorkerToLoginAsync(
        UserManager<EformUser> userManager, BaseDbContext baseDbContext, EformUser login)
        => IsOutsideAdminAndOnlyInGroupsAsync(userManager, baseDbContext, login, LinkableSecurityGroupNames);

    /// <summary>
    /// True when all three hold for <paramref name="login"/>:
    /// <list type="bullet">
    ///   <item>the account is not user id 1;</item>
    ///   <item>it does not hold the admin role;</item>
    ///   <item>every security group it belongs to is one of <paramref name="allowedGroupNames"/>.</item>
    /// </list>
    /// An account in no group at all qualifies, because the fallback rule puts it
    /// in <c>none</c>. Every other account stays exactly as its owner configured it.
    /// Group names are compared in memory and case-sensitively, so a group that
    /// merely resembles an allowed group counts as foreign.
    /// </summary>
    private static async Task<bool> IsOutsideAdminAndOnlyInGroupsAsync(
        UserManager<EformUser> userManager, BaseDbContext baseDbContext, EformUser login,
        IReadOnlyCollection<string> allowedGroupNames)
    {
        var hasAdminRole = await userManager.IsInRoleAsync(login, EformRole.Admin).ConfigureAwait(false);
        var groupNames = await (
            from sgu in baseDbContext.SecurityGroupUsers
            join sg in baseDbContext.SecurityGroups on sgu.SecurityGroupId equals sg.Id
            where sgu.EformUserId == login.Id
            select sg.Name
        ).ToListAsync().ConfigureAwait(false);

        return OnlyInGroups(login.Id, hasAdminRole, groupNames, allowedGroupNames);
    }

    /// <summary>The rule of IsOutsideAdminAndOnlyInGroupsAsync (its one place) on data the caller already loaded.</summary>
    private static bool OnlyInGroups(int loginId, bool hasAdminRole, IEnumerable<string> groupNames,
        IReadOnlyCollection<string> allowedGroupNames) =>
        loginId != 1 && !hasAdminRole && groupNames.All(allowedGroupNames.Contains);

    /// <summary>
    /// IsPluginManagedLoginAsync on data already loaded (the Medarbejdere list, no per-row query):
    /// <paramref name="groupNames"/> = every group of the login, removed groups included, as the async rule reads them.
    /// </summary>
    public static bool IsPluginManagedLogin(int loginId, bool hasAdminRole, IEnumerable<string> groupNames) =>
        OnlyInGroups(loginId, hasAdminRole, groupNames, PluginManagedSecurityGroupNames);

    /// <summary>The ids of every login with the "admin" role, once per Medarbejdere page (admins are few).</summary>
    public static async Task<HashSet<int>> AdminRoleUserIdsAsync(BaseDbContext baseDbContext) =>
        (await baseDbContext.UserRoles
            .Where(ur => baseDbContext.Roles.Any(r => r.Id == ur.RoleId && r.Name == EformRole.Admin))
            .Select(ur => ur.UserId)
            .ToListAsync().ConfigureAwait(false)).ToHashSet();

    /// <summary>
    /// Whether <paramref name="userId"/> is an administrator: the "admin" role, or a live
    /// membership of the "eForm admins" security group (neither the row nor the group removed). Only administrators set a
    /// worker's manager role and managing tags; the time-planning plugin applies the
    /// same rule to its assigned-site settings. False when there is no base context.
    /// </summary>
    public static async Task<bool> IsAdminAsync(BaseDbContext? baseDbContext, int userId)
    {
        if (baseDbContext == null)
        {
            return false;
        }

        // One round trip (D-L10, #1484); the membership test is IsLiveMembership's rule in SQL.
        return await baseDbContext.Users
            .AnyAsync(u => u.Id == userId
                && (baseDbContext.UserRoles.Any(ur => ur.UserId == userId
                        && baseDbContext.Roles.Any(r => r.Id == ur.RoleId && r.Name == EformRole.Admin))
                    || baseDbContext.SecurityGroupUsers.Any(x => x.EformUserId == userId
                        && x.WorkflowState != Constants.WorkflowStates.Removed
                        && x.SecurityGroup.WorkflowState != Constants.WorkflowStates.Removed
                        && x.SecurityGroup.Name == EformAdminsSecurityGroupName)))
            .ConfigureAwait(false);
    }

    internal const string EformUsersSecurityGroupName = "eForm users";
    internal const string KunArkivSecurityGroupName = "Kun arkiv";

    /// <summary>A membership counts when neither the membership row nor its group is removed.</summary>
    internal static bool IsLiveMembership(string? membershipWorkflowState, string? groupWorkflowState) =>
        membershipWorkflowState != Constants.WorkflowStates.Removed
        && groupWorkflowState != Constants.WorkflowStates.Removed;

    /// <summary>The worker's live tag ids as the list shows them: site tags of removed Tag rows left out.</summary>
    private static Task<List<int>> LiveSiteTagIdsAsync(MicrotingDbContext sdkDbContext, int siteId) =>
        sdkDbContext.SiteTags.AsNoTracking()
            .Where(x => x.SiteId == siteId && x.TagId != null
                        && x.WorkflowState != Constants.WorkflowStates.Removed
                        && x.Tag.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.TagId!.Value)
            .ToListAsync();

    /// <summary>
    /// True when <paramref name="siteId"/> or any other live site of the SDK worker <paramref name="workerId"/> has a
    /// live Leder flag, or, while the Rolle-rettigheder switch is on, a leader role (H2). H2 protects the login that
    /// holds the app leader rights too (R17a), so it reads the app union; it only restricts non-admins.
    /// </summary>
    private static async Task<bool> WorkerHasLederSiteAsync(BackendConfigurationPnDbContext dbContext,
        MicrotingDbContext sdkDbContext, int workerId, int siteId)
    {
        var siteIds = await CallerSites.LiveSitesOfWorkersAsync(sdkDbContext, [workerId]).ConfigureAwait(false);
        if (!siteIds.Contains(siteId))
        {
            siteIds.Add(siteId);
        }

        return await HasAppLederSiteAsync(dbContext, siteIds).ConfigureAwait(false);
    }

    /// <summary>
    /// The login's current e-mail belongs to a worker whose live site has a flag, or a leader role while the
    /// Rolle-rettigheder switch is on (R17a). Resigned workers count: their flag is inert but comes back on rehire
    /// (D-L18), so their login stays protected (H2).
    /// </summary>
    private static async Task<bool> LoginHasLederSiteAsync(BackendConfigurationPnDbContext dbContext,
        MicrotingDbContext sdkDbContext, string? loginEmail)
    {
        if (string.IsNullOrWhiteSpace(loginEmail))
        {
            return false;
        }

        var siteIds = await CallerSites.SitesOfWorkersAsync(sdkDbContext, loginEmail).ConfigureAwait(false);
        return await HasAppLederSiteAsync(dbContext, siteIds).ConfigureAwait(false);
    }

    /// <summary>
    /// H2's question: does any of <paramref name="siteIds"/> carry Leder rights anywhere (a tick, or an app leader
    /// role while the switch is on)? With the switch off it is today's tick check. Not a web right: it only refuses.
    /// </summary>
    private static async Task<bool> HasAppLederSiteAsync(BackendConfigurationPnDbContext dbContext,
        IReadOnlyCollection<int> siteIds) =>
        (await LederAssignmentStore.AppLederSiteIdsAsync(dbContext, siteIds).ConfigureAwait(false)).Count > 0;

    /// <summary>Writes an admin's Leder change (LederSaveRules.FlagChange) to the worker's site (D-L15).</summary>
    private static async Task ApplyLederChangeAsync(BackendConfigurationPnDbContext dbContext, LederCaller? caller,
        bool? change, int siteId, ILogger logger)
    {
        if (caller == null || change == null)
        {
            return;
        }

        if (change == true)
        {
            await LederAssignmentStore.GrantSiteAsync(dbContext, siteId, caller.UserId).ConfigureAwait(false);
            logger.LogInformation("Leder granted to site {SiteId} by user {UserId}", siteId, caller.UserId);
        }
        else
        {
            await LederAssignmentStore.RevokeSiteAsync(dbContext, siteId, caller.UserId).ConfigureAwait(false);
            logger.LogInformation("Leder revoked from site {SiteId} by user {UserId}", siteId, caller.UserId);
        }
    }

    /// <summary>
    /// Enforces "every user is in <c>none</c> unless they have another group".
    /// Call AFTER the eForm users / Kun arkiv / Kun tid membership sync, so it sees
    /// the final set: expressing the rule once downstream keeps it true regardless
    /// of which combination of flags moved.
    /// </summary>
    /// <returns>
    /// <c>true</c> only when this call actually added a fallback membership. The
    /// method has several silent no-op arms - admins, a user that already has a
    /// real group, and a user already in <c>none</c> - so a caller that wants to
    /// report how many users it moved cannot infer it from how many it asked
    /// about.
    /// </returns>
    public static async Task<bool> EnsureFallbackSecurityGroupAsync(BaseDbContext baseDbContext, int eformUserId)
    {
        // The primary admin is skipped everywhere else in these paths; keep that.
        if (eformUserId == 1)
        {
            return false;
        }

        // Matches SecurityGroupBackfillService.AssignFallbackGroupToGrouplessUsersAsync's
        // own admin exclusion (same nested Any shape, so the rule reads as the
        // same rule): core strips group memberships from every admin, not just
        // user id 1. Without this, a groupless SECONDARY admin saved through this
        // path would be put in "none" - a state the backfill deliberately avoids,
        // and it would list that admin under /security. The flag-driven group
        // writes elsewhere in this file (WebAccessEnabled / ArchiveEnabled /
        // "Kun tid") guard `user != null`, some also `user.Id != 1`; admin logins
        // do not reach them, because CreateDeviceUser refuses admin accounts
        // and UpdateDeviceUser clears `user` for them.
        var isAdmin = await baseDbContext.UserRoles.AnyAsync(ur => ur.UserId == eformUserId
            && baseDbContext.Roles.Any(r => r.Id == ur.RoleId && r.Name == EformRole.Admin))
            .ConfigureAwait(false);
        if (isAdmin)
        {
            return false;
        }

        var noneGroupId = await GetOrCreateSecurityGroupId(baseDbContext, NoPermissionsSecurityGroupName)
            .ConfigureAwait(false);

        // SecurityGroup.Name carries no unique index (or any index), so
        // GetOrCreateSecurityGroupId's check-then-act read-then-insert can race and
        // leave two "none" groups with distinct ids. Matching fallback memberships
        // against only the single id resolved above would then misread a membership
        // in the OTHER "none" group as a real group. Match by NAME instead, so every
        // duplicate "none" group is still recognised as a fallback membership.
        var membershipsWithGroupNames = await (
            from sgu in baseDbContext.SecurityGroupUsers
            join sg in baseDbContext.SecurityGroups on sgu.SecurityGroupId equals sg.Id
            where sgu.EformUserId == eformUserId
            select new { Membership = sgu, sg.Name }
        ).ToListAsync().ConfigureAwait(false);

        var noneMemberships = membershipsWithGroupNames
            .Where(x => x.Name == NoPermissionsSecurityGroupName)
            .Select(x => x.Membership)
            .ToList();
        var hasRealGroup = membershipsWithGroupNames.Any(x => x.Name != NoPermissionsSecurityGroupName);

        if (hasRealGroup)
        {
            if (noneMemberships.Count > 0)
            {
                baseDbContext.SecurityGroupUsers.RemoveRange(noneMemberships);
                await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
            }

            return false;
        }

        if (noneMemberships.Count > 0)
        {
            return false;
        }

        var membership = new SecurityGroupUser
        {
            EformUserId = eformUserId,
            SecurityGroupId = noneGroupId
        };
        baseDbContext.SecurityGroupUsers.Add(membership);

        try
        {
            await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // The read above and this insert are not one atomic step, so two saves
            // for the same worker running concurrently can both decide to add the
            // fallback. SecurityGroupUsers carries a unique index on
            // (EformUserId, SecurityGroupId), so the loser's INSERT is rejected -
            // but the state it wanted is the state the other save produced, which is
            // success, not failure. Detach first: a failed SaveChanges leaves the
            // entity tracked as Added, and the next SaveChanges on this context
            // would replay the same doomed INSERT.
            baseDbContext.Entry(membership).State = EntityState.Detached;

            var addedByTheRaceWinner = await baseDbContext.SecurityGroupUsers
                .AnyAsync(x => x.EformUserId == eformUserId && x.SecurityGroupId == noneGroupId)
                .ConfigureAwait(false);
            if (!addedByTheRaceWinner)
            {
                // Not the duplicate we tolerate - something else went wrong.
                throw;
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// Runs Identity's own user validators (username/email format, and
    /// uniqueness including <c>RequireUniqueEmail</c>) against a candidate
    /// address, without writing anything: <paramref name="candidate"/> is a
    /// throwaway object, never added to a DbContext, so this is a pure read -
    /// safe to call before any SDK or Identity write. <paramref name="existingUserId"/>
    /// is the id of the account this save would be updating, if any (0 for a
    /// brand-new login), so the validators' own "is this the same row" check
    /// excludes it - exactly what the real CreateAsync/UpdateAsync call would
    /// decide, with nothing written yet.
    /// </summary>
    private static Task<IdentityResult> ValidateCandidateEmailAsync(
        UserManager<EformUser> userManager, string candidateEmail, int existingUserId) =>
        ValidateCandidateLoginAsync(userManager, candidateEmail, candidateEmail, existingUserId);

    /// <summary>As <see cref="ValidateCandidateEmailAsync"/>, for a login whose user name differs from its e-mail.</summary>
    private static async Task<IdentityResult> ValidateCandidateLoginAsync(
        UserManager<EformUser> userManager, string candidateUserName, string candidateEmail, int existingUserId)
    {
        var candidate = new EformUser { Id = existingUserId, Email = candidateEmail, UserName = candidateUserName };
        foreach (var validator in userManager.UserValidators)
        {
            var result = await validator.ValidateAsync(userManager, candidate).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return result;
            }
        }

        return IdentityResult.Success;
    }

    /// <summary>
    /// Resolves an existing login by username-or-email WITHOUT writing anything.
    /// Production's own <c>UserService.GetByUsernameAsync</c> falls back to an
    /// email lookup by renaming and SAVING whatever account it finds there -
    /// itself a write neither CreateDeviceUser nor UpdateDeviceUser can risk
    /// before every refusal check below has had a chance to run. It is also
    /// not null-safe the way this needs: <c>UserManager.FindByNameAsync</c>
    /// throws <see cref="ArgumentNullException"/> on a null username, and a
    /// worker's email can genuinely be null (a population core's own
    /// DeviceUsersService seeded before eform-angular-frontend commit
    /// 36f3a82c8), so an unguarded call here would make every such worker
    /// uneditable. Returns null for a null/empty email instead of throwing.
    /// </summary>
    internal static async Task<EformUser?> FindLoginWithoutSideEffectsAsync(
        UserManager<EformUser> userManager, string? email)
    {
        if (string.IsNullOrEmpty(email))
        {
            return null;
        }

        return await userManager.FindByNameAsync(email).ConfigureAwait(false)
               ?? await userManager.FindByEmailAsync(email).ConfigureAwait(false);
    }

    /// <summary>
    /// The login of a worker's stored address: the raw address first, then the address with invisible characters
    /// removed (<see cref="WorkerEmailSanitizer.Clean"/>). Shared by the save and the Medarbejdere read-back.
    /// </summary>
    internal static async Task<EformUser?> FindLoginByStoredAddressAsync(
        UserManager<EformUser> userManager, string? storedEmail)
    {
        var login = await FindLoginWithoutSideEffectsAsync(userManager, storedEmail).ConfigureAwait(false);
        var cleanEmail = WorkerEmailSanitizer.Clean(storedEmail);
        if (login == null && !string.Equals(cleanEmail, storedEmail, StringComparison.Ordinal))
        {
            login = await FindLoginWithoutSideEffectsAsync(userManager, cleanEmail).ConfigureAwait(false);
        }

        return login;
    }

    /// <summary>
    /// A worker's address as the save and the list read it: <see cref="WorkerEmailSanitizer.Clean"/>, and the
    /// phone-only synthetic address counts as no address (it is never a worker's own).
    /// </summary>
    internal static string? CleanWorkerEmail(string? email)
    {
        var clean = WorkerEmailSanitizer.Clean(email);
        return PhoneOnlyLogin.IsSynthetic(clean) ? null : clean;
    }

    /// <summary>The E.164 login of a phone-only worker: no address and a phone that is a number; else null.</summary>
    private static string? PhoneOnlyLoginOf(string? email, string? phone) =>
        string.IsNullOrEmpty(email) ? PhoneOnlyLogin.ToE164(phone) : null;

    /// <summary>The login's user name and e-mail: the address for both, or (phone-only) the number and its synthetic address.</summary>
    private static (string UserName, string Email) LoginShapeOf(string? email, string? e164)
    {
        if (!string.IsNullOrEmpty(email))
        {
            return (email, email);
        }

        if (string.IsNullOrEmpty(e164))
        {
            throw new ArgumentException("A login needs an e-mail or an E.164 phone.", nameof(e164));
        }

        return (e164, PhoneOnlyLogin.SyntheticEmail(e164));
    }

    /// <summary>True when giving <paramref name="user"/> that shape renames it (user name or e-mail differ).</summary>
    private static bool ShapeRenames(EformUser user, string? email, string? e164)
    {
        var (userName, shapeEmail) = LoginShapeOf(email, e164);
        return !string.Equals(user.Email, shapeEmail, StringComparison.OrdinalIgnoreCase)
               || !string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gives <paramref name="user"/> the e-mail shape (UserName = Email = address; the phone is left to the caller) or,
    /// with no e-mail, the phone-only shape (Ruling 10): UserName and PhoneNumber = E.164, Email = the synthetic
    /// address, EmailConfirmed (the tenant's "enabled").
    /// </summary>
    internal static void ApplyLoginShape(EformUser user, string? email, string? e164)
    {
        (user.UserName, user.Email) = LoginShapeOf(email, e164);
        if (string.IsNullOrEmpty(email))
        {
            user.PhoneNumber = e164;
            user.EmailConfirmed = true;
        }
    }

    /// <summary>
    /// Why a phone-only login for <paramref name="phone"/> cannot be saved, or null. Read-only, so it runs before any
    /// write. Refused (Ruling 11/12): a number that is not E.164; a number or synthetic address another user holds; a
    /// number another live worker without an e-mail has. <paramref name="updateFailureKey"/>: null on create, where (as
    /// the e-mail create pre-check) only a format/duplicate verdict refuses; on update every validation failure refuses,
    /// reported with this key when it is no format/duplicate one, so the SDK worker and the login never get out of step.
    /// </summary>
    private static async Task<string?> PhoneOnlyLoginRefusalAsync(UserManager<EformUser> userManager,
        MicrotingDbContext sdkDbContext, string? phone, int ownUserId, int ownWorkerId,
        string? updateFailureKey = null)
    {
        var e164 = PhoneOnlyLogin.ToE164(phone);
        if (e164 == null)
        {
            return PhoneNumberIsNotValidKey;
        }

        // Each lookup on its own: the number and the synthetic address can be held by two different users.
        var byUserName = await userManager.FindByNameAsync(e164).ConfigureAwait(false);
        var byEmail = await userManager.FindByEmailAsync(PhoneOnlyLogin.SyntheticEmail(e164)).ConfigureAwait(false);
        if ((byUserName != null && byUserName.Id != ownUserId) || (byEmail != null && byEmail.Id != ownUserId))
        {
            return PhoneIsAlreadyInUseKey;
        }

        if (await SyntheticStoredByAnotherWorkerAsync(sdkDbContext, e164, ownWorkerId).ConfigureAwait(false)
            || await NumberOfAnotherWorkerWithoutEmailAsync(sdkDbContext, e164, ownWorkerId).ConfigureAwait(false))
        {
            return PhoneIsAlreadyInUseKey;
        }

        var validation = await ValidateCandidateLoginAsync(userManager, e164, PhoneOnlyLogin.SyntheticEmail(e164),
            ownUserId).ConfigureAwait(false);
        if (validation.Succeeded || (updateFailureKey == null && !IsEmailValidationFailure(validation)))
        {
            return null;
        }

        return EmailRefusalErrorKey(validation, updateFailureKey ?? PhoneNumberIsNotValidKey, phoneOnly: true);
    }

    /// <summary>True when a login holds the number as its user name or its synthetic address as its e-mail.</summary>
    private static async Task<bool> NumberHeldByLoginAsync(UserManager<EformUser> userManager, string e164) =>
        await userManager.FindByNameAsync(e164).ConfigureAwait(false) != null
        || await userManager.FindByEmailAsync(PhoneOnlyLogin.SyntheticEmail(e164)).ConfigureAwait(false) != null;

    /// <summary>True when another live worker already stores the synthetic address of <paramref name="e164"/>.</summary>
    private static Task<bool> SyntheticStoredByAnotherWorkerAsync(MicrotingDbContext sdkDbContext, string e164,
        int ownWorkerId)
    {
        var synthetic = PhoneOnlyLogin.SyntheticEmail(e164);
        return sdkDbContext.Workers.AsNoTracking().AnyAsync(x => x.Id != ownWorkerId && x.Email == synthetic
            && x.WorkflowState != Constants.WorkflowStates.Removed);
    }

    /// <summary>
    /// True when another live worker without an address (null, "" or the synthetic one) has the number: the number
    /// would then be the phone-only login of two workers, so it is not given to either by a save.
    /// </summary>
    private static async Task<bool> NumberOfAnotherWorkerWithoutEmailAsync(MicrotingDbContext sdkDbContext,
        string e164, int ownWorkerId)
    {
        var phonesOfWorkersWithoutEmail = await sdkDbContext.Workers.AsNoTracking()
            .Where(x => x.Id != ownWorkerId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => (x.Email == null || x.Email == "" || x.Email.EndsWith("@" + PhoneOnlyLogin.Domain))
                        && x.PhoneNumber != null)
            .Select(x => x.PhoneNumber)
            .ToListAsync().ConfigureAwait(false);
        return phonesOfWorkersWithoutEmail.Any(x => PhoneOnlyLogin.ToE164(x) == e164);
    }

    /// <summary>
    /// True when an <see cref="IdentityResult"/> failed because another
    /// account already owns the candidate address, as opposed to a format
    /// refusal (e.g. non-ASCII characters Identity's default
    /// AllowedUserNameCharacters excludes).
    /// </summary>
    private static bool IsEmailCollision(IdentityResult validation) =>
        validation.Errors.Any(e => e.Code is "DuplicateUserName" or "DuplicateEmail");

    /// <summary>
    /// The full set of error codes ValidateCandidateEmailAsync's own
    /// UserValidators can ever produce - a collision, or a format refusal
    /// (e.g. non-ASCII characters, or a malformed address). Anything else
    /// (e.g. <c>ConcurrencyFailure</c> from a real UpdateAsync/CreateAsync
    /// call, which runs more than just UserValidators) is not an email
    /// problem at all, and must not be reported to the caller as one.
    /// </summary>
    private static bool IsEmailValidationFailure(IdentityResult validation) =>
        validation.Errors.All(e => e.Code is
            "DuplicateUserName" or "DuplicateEmail" or "InvalidUserName" or "InvalidEmail");

    /// <summary>Result-message keys that CreateDeviceUser and UpdateDeviceUser return as the result's Message.</summary>
    private const string EmailIsAlreadyInUseKey = "EmailIsAlreadyInUse";
    private const string EmailIsNotValidKey = "EmailIsNotValid";
    private const string PhoneIsAlreadyInUseKey = "PhoneIsAlreadyInUse";
    private const string PhoneNumberIsNotValidKey = "PhoneNumberIsNotValid";
    private const string PhoneSharedResolveBeforeResignKey = "PhoneSharedResolveBeforeResign";
    private const string DeviceUserCouldNotBeUpdatedKey = "DeviceUserCouldNotBeUpdated";
    private const string DeviceUserCouldNotBeCreatedKey = "DeviceUserCouldNotBeCreated";

    /// <summary>
    /// Distinguishes a collision (another account already owns the address)
    /// from a format refusal, so the caller can return the matching existing
    /// result key - and returns <paramref name="otherFailureKey"/> for a result
    /// that is not an email-validation failure at all, e.g. a genuine
    /// UpdateAsync/CreateAsync race reported as <c>ConcurrencyFailure</c>.
    /// The caller passes its own generic failure key, so a failed create is
    /// reported as a create failure and a failed update as an update failure.
    /// </summary>
    private static string EmailRefusalErrorKey(IdentityResult validation, string otherFailureKey,
        bool phoneOnly = false)
    {
        if (IsEmailCollision(validation))
        {
            // Ruling 12: a phone-only login's DuplicateUserName/DuplicateEmail is its number in use.
            return phoneOnly ? PhoneIsAlreadyInUseKey : EmailIsAlreadyInUseKey;
        }

        if (IsEmailValidationFailure(validation))
        {
            return phoneOnly ? PhoneNumberIsNotValidKey : EmailIsNotValidKey;
        }

        return otherFailureKey;
    }

    private static async Task EnsureCoreGroupPermissions(BaseDbContext baseDbContext, int groupId,
        string[] enabledClaimNames)
    {
        var permissions = await baseDbContext.Permissions.ToListAsync().ConfigureAwait(false);
        foreach (var permission in permissions)
        {
            if (!enabledClaimNames.Contains(permission.ClaimName)) continue;

            var existing = await baseDbContext.GroupPermissions
                .FirstOrDefaultAsync(x => x.SecurityGroupId == groupId && x.PermissionId == permission.Id)
                .ConfigureAwait(false);
            if (existing == null)
            {
                var gp = new GroupPermission
                {
                    PermissionId = permission.Id,
                    SecurityGroupId = groupId
                };
                baseDbContext.GroupPermissions.Add(gp);
            }
        }
        await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
    }

    private static async Task EnsurePluginGroupPermissions(IPluginDbContext pluginDbContext, int groupId,
        string[] enabledClaimNames)
    {
        var permissions = await pluginDbContext.PluginPermissions.ToListAsync().ConfigureAwait(false);
        foreach (var permission in permissions)
        {
            var existing = await pluginDbContext.PluginGroupPermissions
                .FirstOrDefaultAsync(x => x.GroupId == groupId && x.PermissionId == permission.Id
                    && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ConfigureAwait(false);
            if (existing == null)
            {
                var pgp = new PluginGroupPermission
                {
                    GroupId = groupId,
                    PermissionId = permission.Id,
                    IsEnabled = enabledClaimNames.Contains(permission.ClaimName)
                };
                pgp.Create(pluginDbContext);
            }
        }
    }

    public static async Task<OperationResult> Create(PropertyAssignWorkersModel createModel,
        Core core,
        IUserService userService,
        BackendConfigurationPnDbContext backendConfigurationPnDbContext,
        CaseTemplatePnDbContext caseTemplatePnDbContext,
        IBackendConfigurationLocalizationService? localizationService)
        {
            try
            {
                List<PropertyWorker> propertyWorkers = [];
                List<int> documentIds = [];
                foreach (var propertyAssignment in createModel.Assignments
                             .Select(propertyAssignmentWorkerModel => new PropertyWorker
                             {
                                 WorkerId = createModel.SiteId,
                                 PropertyId = propertyAssignmentWorkerModel.PropertyId,
                                 CreatedByUserId = userService.UserId,
                                 UpdatedByUserId = userService.UserId,
                             }))
                {
                    propertyAssignment.TaskManagementEnabled = createModel.TaskManagementEnabled;
                    await propertyAssignment.Create(backendConfigurationPnDbContext).ConfigureAwait(false);
                    var documents = await caseTemplatePnDbContext.DocumentProperties
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.PropertyId == propertyAssignment.PropertyId).ToListAsync();
                    foreach (var document in documents)
                    {
                        if (!documentIds.Contains(document.DocumentId))
                        {
                            documentIds.Add(document.DocumentId);
                        }
                    }
                    propertyWorkers.Add(propertyAssignment);

                }
                foreach (var documentId in documentIds)
                {
                    var document = await caseTemplatePnDbContext.Documents
                        .Include(x => x.DocumentSites)
                        .FirstOrDefaultAsync(x => x.Id == documentId).ConfigureAwait(false);
                    if (document == null)
                    {
                        continue;
                    }
                    foreach (var documentSite in document.DocumentSites.Where(x => x.WorkflowState != Constants.WorkflowStates.Removed))
                    {
                        if (documentSite.SdkCaseId != 0)
                        {
                            await core.CaseDelete(documentSite.SdkCaseId);
                        }

                        await documentSite.Delete(caseTemplatePnDbContext);
                    }

                    await DocumentHelper.DeployDocumentAsync(documentId, core, backendConfigurationPnDbContext, caseTemplatePnDbContext).ConfigureAwait(false);
                }

                await WorkOrderHelper.WorkorderFlowDeployEform(propertyWorkers, core, userService,
                    backendConfigurationPnDbContext, localizationService, false).ConfigureAwait(false);

                return new OperationResult(true,"SuccessfullyAssignmentsCreatingProperties");
            }
            catch (Exception e)
            {
                SentrySdk.CaptureException(e);
                Console.WriteLine(e.Message);
                Console.WriteLine(e.StackTrace);
                // Log.LogException(e.Message);
                // Log.LogException(e.StackTrace);
                return new OperationResult(false, "ErrorWhileAssignmentsCreatingProperties");
            }
        }

        public static async Task<OperationResult> Update(PropertyAssignWorkersModel updateModel, Core core,
            IUserService userService, BackendConfigurationPnDbContext backendConfigurationPnDbContext,
            CaseTemplatePnDbContext caseTemplatePnDbContext, IBackendConfigurationLocalizationService? localizationService, ItemsPlanningPnDbContext itemsPlanningPnDbContext)
        {
            try
            {
                var sdkDbContext = core.DbContextHelper.GetDbContext();
                updateModel.Assignments = updateModel.Assignments.Where(x => x.IsChecked).ToList();
                List<int> documentIds = [];

                var assignments = await backendConfigurationPnDbContext.PropertyWorkers
                    .Where(x => x.WorkerId == updateModel.SiteId)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync().ConfigureAwait(false);

                var assignmentsForDelete = assignments
                    .Where(x => !updateModel.Assignments.Select(y => y.PropertyId).Contains(x.PropertyId))
                    .ToList();

                // Authoritative backend block, checked before any write: a worker named on an
                // active event of a property cannot be unassigned from that property. Worker
                // tags are not counted: tag membership already ends with the property link
                // (CalendarAssignmentResolver's property scope), the same per-property lock
                // the UI shows (NumberOfTasksAssigned).
                foreach (var propertyAssignment in assignmentsForDelete)
                {
                    if (await ActiveEventsAssignedTo(backendConfigurationPnDbContext, updateModel.SiteId, [])
                            .AnyAsync(x => x.PropertyId == propertyAssignment.PropertyId).ConfigureAwait(false))
                    {
                        return new OperationResult(false, WorkerStillAssignedToEventsCannotUnassignPropertyKey);
                    }
                }

                foreach (var propertyWorker in assignments)
                {
                    propertyWorker.TaskManagementEnabled = updateModel.TaskManagementEnabled;
                    await propertyWorker.Update(backendConfigurationPnDbContext).ConfigureAwait(false);
                }

                var assignmentsForCreate = updateModel.Assignments
                    .Select(x => x.PropertyId)
                    .Where(x => !assignments.Select(y => y.PropertyId).Contains(x))
                    .ToList();
                List<PropertyWorker> propertyWorkers = [];

                foreach (var propertyAssignment in assignmentsForCreate
                             .Select(propertyAssignmentWorkerModel => new PropertyWorker
                             {
                                 WorkerId = updateModel.SiteId,
                                 PropertyId = propertyAssignmentWorkerModel,
                                 CreatedByUserId = userService.UserId,
                                 UpdatedByUserId = userService.UserId,
                                 TaskManagementEnabled = updateModel.TaskManagementEnabled
                             }))
                {
                    await propertyAssignment.Create(backendConfigurationPnDbContext).ConfigureAwait(false);

                    propertyWorkers.Add(propertyAssignment);
                    var documents = await caseTemplatePnDbContext.DocumentProperties
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.PropertyId == propertyAssignment.PropertyId)
                        .ToListAsync();
                    foreach (var document in documents)
                    {
                        if (!documentIds.Contains(document.DocumentId))
                        {
                            documentIds.Add(document.DocumentId);
                        }
                    }
                }

                foreach (var propertyAssignment in assignmentsForDelete)
                {
                    var property = await backendConfigurationPnDbContext.Properties
                        .Where(x => x.Id == propertyAssignment.PropertyId)
                        .SingleAsync().ConfigureAwait(false);

                    // Clean up first, unlink after: a cleanup that throws must leave the worker
                    // linked to the property, not unlinked with half its assignments left (#1376).
                    await DeleteAllEntriesForPropertyAssignment(propertyAssignment, core, property, sdkDbContext, caseTemplatePnDbContext, backendConfigurationPnDbContext, itemsPlanningPnDbContext).ConfigureAwait(false);

                    propertyAssignment.UpdatedByUserId = userService.UserId;
                    await propertyAssignment.Delete(backendConfigurationPnDbContext).ConfigureAwait(false);
                    if (propertyAssignment.EntityItemId != null)
                    {
                        await core.EntityItemDelete((int)propertyAssignment.EntityItemId).ConfigureAwait(false);
                    }

                    var entityItems = await sdkDbContext.EntityItems
                        .Where(x => x.EntityGroupId == property.EntitySelectListDeviceUsers)
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .OrderBy(x => x.Name)
                        .AsNoTracking()
                        .ToListAsync().ConfigureAwait(false);

                    int entityItemIncrementer = 0;
                    foreach (var entity in entityItems)
                    {
                        await core.EntityItemUpdate(entity.Id, entity.Name, entity.Description,
                            entity.EntityItemUid, entityItemIncrementer).ConfigureAwait(false);
                        entityItemIncrementer++;
                    }
                }

                if(assignmentsForDelete.Any())
                {
                    await WorkOrderHelper.RetractEform(assignmentsForDelete, true, core, userService.UserId, backendConfigurationPnDbContext).ConfigureAwait(false);
                    await WorkOrderHelper.RetractEform(assignmentsForDelete, false, core, userService.UserId, backendConfigurationPnDbContext).ConfigureAwait(false);
                }

                foreach (var documentId in documentIds)
                {
                    var documentSites = caseTemplatePnDbContext.DocumentSites
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.DocumentId == documentId).ToList();

                    foreach (var documentSite in documentSites)
                    {
                        if (documentSite.SdkCaseId != 0)
                        {
                            await core.CaseDelete(documentSite.SdkCaseId);
                        }

                        await documentSite.Delete(caseTemplatePnDbContext);
                    }

                    await DocumentHelper.DeployDocumentAsync(documentId, core, backendConfigurationPnDbContext, caseTemplatePnDbContext).ConfigureAwait(false);
                }

                if (!updateModel.TaskManagementEnabled)
                {
                    foreach (var propertyWorker in assignments)
                    {
                        if (propertyWorker.EntityItemId != null)
                        {
                            await core.EntityItemDelete((int)propertyWorker.EntityItemId).ConfigureAwait(false);

                            await WorkOrderHelper.RetractEform([propertyWorker], true, core, userService.UserId, backendConfigurationPnDbContext).ConfigureAwait(false);
                        }
                    }
                }
                else
                {
                    foreach (var propertyWorker in assignments)
                    {
                        if (!propertyWorkers.Any(x =>
                                x.WorkerId == propertyWorker.WorkerId && x.PropertyId == propertyWorker.PropertyId))
                        {
                            propertyWorkers.Add(propertyWorker);
                        }
                    }
                }

                await WorkOrderHelper.WorkorderFlowDeployEform(propertyWorkers, core, userService,
                    backendConfigurationPnDbContext, localizationService, false).ConfigureAwait(false);
                return new OperationResult(true,"SuccessfullyUpdateAssignmentsProperties");
            }
            catch (Exception e)
            {
                SentrySdk.CaptureException(e);
                Console.WriteLine(e.Message);
                Console.WriteLine(e.StackTrace);
                return new OperationResult(false,
                    "ErrorWhileUpdateAssignmentsProperties");
            }
        }

        /// <summary>
        /// The phone as the login user carries it to my.microting.com: E.164 the way the host's
        /// ContactVerificationService.ToE164 reads it (spaces and dashes dropped, a leading 00 is +,
        /// 8 digits not starting with 0 are Danish +45). A value that does not parse is kept as
        /// typed (trimmed); a blank one is null.
        /// </summary>
        internal static string? NormalizedUserPhone(string? phoneNumber)
        {
            if (string.IsNullOrWhiteSpace(phoneNumber))
            {
                return null;
            }

            var trimmed = phoneNumber.Trim();
            var compact = new string(trimmed.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
            if (compact.StartsWith("00", StringComparison.Ordinal))
            {
                compact = "+" + compact[2..];
            }
            else if (compact.Length == 8 && compact[0] != '0' && compact.All(char.IsAsciiDigit))
            {
                compact = "+45" + compact;
            }

            return compact.Length is >= 8 and <= 16 && compact[0] == '+' && compact[1] != '0' &&
                   compact.Skip(1).All(char.IsAsciiDigit)
                ? compact
                : trimmed;
        }

        /// <summary>
        /// What a worker save writes to the login user's phone; null leaves it as it is. The dialog's
        /// field shows the SDK Worker's phone, while a confirm on Profile / my.microting.com changes the
        /// login user's, so the login user's phone is only overwritten when the admin changed the
        /// worker's number in this save, or when the login user has none. A cleared number is written
        /// as "" (not null) so the sync clears it on my.microting.com too.
        /// </summary>
        internal static string? UserPhoneToWrite(string? previousWorkerPhone, string? submittedPhone,
            string? currentUserPhone)
        {
            var submitted = NormalizedUserPhone(submittedPhone);
            if (submitted != NormalizedUserPhone(previousWorkerPhone))
            {
                return submitted ?? "";
            }

            return string.IsNullOrEmpty(currentUserPhone) ? submitted : null;
        }

        /// <summary>
        /// Calendar follow-up of a device-user edit. Events carrying a tag the worker joined or
        /// left are reconciled (deploy/retract plus translation). A language change (#1384)
        /// deploys nothing: it only fills the missing title/description translations, in the new
        /// language, of the events this worker receives - assigned explicitly, or through a team
        /// on a property the worker is linked to (the resolver's property scope).
        /// </summary>
        /// <param name="newLanguage">The worker's new language when it changed, else null.</param>
        private static async Task SyncCalendarAfterDeviceUserUpdateAsync(
            Services.CalendarAssignmentReconciliation.ICalendarAssignmentReconciliationService? reconciliationService,
            Services.TaskTranslation.ITaskTranslationFiller? translationFiller,
            BackendConfigurationPnDbContext backendConfigurationPnDbContext,
            int siteId,
            List<int> changedTagIds,
            List<int> currentTagIds,
            Language? newLanguage)
        {
            if (changedTagIds.Count > 0 && reconciliationService != null)
            {
                await reconciliationService.ReconcileEventsForWorkerTagsAsync(changedTagIds).ConfigureAwait(false);
            }

            // Danish is the source language and an inactive language is never a target.
            if (translationFiller == null || newLanguage is not { IsActive: true }
                || string.Equals((newLanguage.LanguageCode ?? "").Split('-')[0], "da", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var propertyIds = await backendConfigurationPnDbContext.PropertyWorkers
                .Where(x => x.WorkerId == siteId && x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.PropertyId)
                .ToListAsync().ConfigureAwait(false);

            var events = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed && x.Status)
                .Where(x =>
                    x.PlanningSites.Any(y => y.WorkflowState != Constants.WorkflowStates.Removed && y.SiteId == siteId)
                    || (propertyIds.Contains(x.PropertyId)
                        && x.AreaRulePlanningWorkerTags.Any(wt => wt.WorkflowState != Constants.WorkflowStates.Removed
                                                                  && currentTagIds.Contains(wt.TagId))))
                .Select(x => new { x.AreaRuleId, x.ItemPlanningId })
                .ToListAsync().ConfigureAwait(false);

            // One filler for all events: once the translator fails, the rest are not attempted.
            foreach (var evt in events)
            {
                await translationFiller.FillMissingForEventAsync(evt.AreaRuleId, evt.ItemPlanningId, [siteId])
                    .ConfigureAwait(false);
            }
        }

        public static async Task<OperationResult> UpdateDeviceUser(DeviceUserModel deviceUserModel, Core core,
            int userId,
            IUserService userService,
            UserManager<EformUser> userManager,
            BackendConfigurationPnDbContext backendConfigurationPnDbContext,
            TimePlanningPnDbContext timePlanningDbContext,
            BaseDbContext baseDbContext,
            ILogger logger,
            ItemsPlanningPnDbContext itemsPlanningPnDbContext,
            Services.CalendarAssignmentReconciliation.ICalendarAssignmentReconciliationService? reconciliationService = null,
            Services.TaskTranslation.ITaskTranslationFiller? translationFiller = null,
            LederCaller? lederCaller = null,
            // Live updates: called with the SDK Sites.Id once the worker row (resignation, tags)
            // has been saved, whatever this method then returns.
            Action<int>? workerSaved = null,
            // Live updates: called with the login's EformUser.Id once IsActive = false has been
            // written for it (a resignation), so connections of that login without a site end too.
            Action<int>? loginDeactivated = null)
        {
            deviceUserModel.UserFirstName = deviceUserModel.UserFirstName.Trim();
            deviceUserModel.UserLastName = deviceUserModel.UserLastName.Trim();
            deviceUserModel.WorkerEmail = CleanWorkerEmail(deviceUserModel.WorkerEmail);
            try
            {
                if (deviceUserModel.SiteMicrotingUid == 0)
                {
                    deviceUserModel.SiteMicrotingUid = (int) deviceUserModel.SiteUid!;
                }
                var sdkDbContext = core.DbContextHelper.GetDbContext();
                var language = sdkDbContext.Languages.Single(x => x.LanguageCode == deviceUserModel.LanguageCode);
                var siteDto = await core.SiteRead(deviceUserModel.SiteMicrotingUid).ConfigureAwait(false);
                var oldSiteName = siteDto.SiteName;
                if (siteDto.WorkerUid == null) return new OperationResult(false, "DeviceUserNotFound");
                {
                    // var workerDto = await core.Advanced_WorkerRead((int)siteDto.WorkerUid);
                    var worker = await sdkDbContext.Workers.FirstOrDefaultAsync(x => x.MicrotingUid == siteDto.WorkerUid).ConfigureAwait(false);
                    if (worker == null) return new OperationResult(false, "DeviceUserCouldNotBeObtained");
                    var site = await sdkDbContext.Sites
                        .Include(x => x.SiteTags)
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.MicrotingUid ==deviceUserModel.SiteMicrotingUid)
                        .FirstAsync();

                    var siteTagIds = site.SiteTags
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.TagId != null)
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(x => x.TagId!.Value)
                        .ToList();

                    {
                        // A stored synthetic address is the phone-only worker's "no address" (Ruling 10).
                        var oldEmail = PhoneOnlyLogin.IsSynthetic(worker.Email) ? null : worker.Email;
                        var fullName = deviceUserModel.UserFirstName + " " + deviceUserModel.UserLastName;

                        // A phone-only worker (no e-mail, a phone that is E.164): its number is the login
                        // (Ruling 10), and the SDK worker stores its synthetic address (sdkEmail below). A number that does not normalise
                        // is refused when it changed in this save (Ruling 11); an unchanged one falls through
                        // to the placeholder below, as before.
                        // keepLoginAsIs: the save leaves the login side alone (nothing created, renamed or given
                        // the placeholder) - see the unchanged-number rule below. A changed number shared with
                        // another worker without an address is refused below.
                        var phoneChanged = NormalizedUserPhone(worker.PhoneNumber)
                                           != NormalizedUserPhone(deviceUserModel.PhoneNumber);
                        var phoneLogin = PhoneOnlyLoginOf(deviceUserModel.WorkerEmail, deviceUserModel.PhoneNumber);
                        var keepLoginAsIs = false;
                        if (string.IsNullOrEmpty(deviceUserModel.WorkerEmail)
                            && !string.IsNullOrWhiteSpace(deviceUserModel.PhoneNumber))
                        {
                            if (phoneLogin == null && phoneChanged)
                            {
                                return new OperationDataResult<int>(false, PhoneNumberIsNotValidKey);
                            }

                            // An unchanged number on a worker without a real e-mail takes the phone-only path like
                            // a changed one - an ordinary edit gives a worker without a login a phone-only login
                            // (owner decision, round 4) - except: a placeholder (or other non-phone) login keeps
                            // today's path, and a number another worker without an address shares leaves the
                            // login side alone.
                            if (phoneLogin != null && !LederSaveRules.IsListedLoginAddress(oldEmail))
                            {
                                var storedLogin = await FindLoginByStoredAddressAsync(userManager, worker.Email)
                                    .ConfigureAwait(false);
                                if (storedLogin != null && !PhoneOnlyLogin.IsSynthetic(storedLogin.Email))
                                {
                                    // A placeholder (or other non-phone) login: today's path keeps it, also when the
                                    // number changes - it is not renamed to the number.
                                    phoneLogin = null;
                                }
                                else if (!phoneChanged
                                         && (await NumberOfAnotherWorkerWithoutEmailAsync(sdkDbContext, phoneLogin,
                                                 worker.Id).ConfigureAwait(false) is var numberShared && numberShared
                                             || (storedLogin == null
                                                 && await NumberHeldByLoginAsync(userManager, phoneLogin)
                                                     .ConfigureAwait(false))))
                                {
                                    // A number another worker without an address shares, or one a login this worker
                                    // is not linked to already holds (e.g. a removed worker's leftover): that login is
                                    // not known to be this worker's, so none is created or changed - and the worker's
                                    // own fields still save, as on stable. A changed number is refused below.
                                    // Fail closed only where ownership is ambiguous: with the number shared with
                                    // another live worker, a resignation that leaves an active login on it open is
                                    // refused rather than reported as done. A leftover login no live worker owns is
                                    // left untouched and the worker resigns normally.
                                    if (numberShared && deviceUserModel.Resigned && !worker.Resigned
                                        && await userManager.FindByNameAsync(phoneLogin).ConfigureAwait(false) is
                                            { IsActive: true })
                                    {
                                        logger.LogWarning(
                                            "[UpdateDeviceUser] refusing to resign worker {WorkerId}: an active login uses a number it shares",
                                            worker.Id);
                                        return new OperationDataResult<int>(false, PhoneSharedResolveBeforeResignKey);
                                    }

                                    logger.LogInformation(
                                        "[UpdateDeviceUser] worker {WorkerId}: number unchanged - saving its own fields, leaving the login side as it is",
                                        worker.Id);
                                    phoneLogin = null;
                                    keepLoginAsIs = true;
                                    deviceUserModel.WorkerEmail = oldEmail;
                                }
                            }

                            if (phoneLogin != null)
                            {
                                deviceUserModel.WorkerEmail = null;
                            }
                        }

                        if (phoneLogin == null && !keepLoginAsIs && (string.IsNullOrEmpty(deviceUserModel.WorkerEmail) || !deviceUserModel.WorkerEmail.Contains("@") && deviceUserModel.TimeRegistrationEnabled == false))
                        {
                            // generate a fake email
                            deviceUserModel.WorkerEmail = $"user_{worker.Id}_{siteDto.SiteId}@microting.invalid".ToLower();
                            // return new OperationResult(false, "EmailIsNotValid");
                        }

                        // Runs AFTER the fake-address substitution above: otherwise a
                        // genuinely empty/absent WorkerEmail ("") is checked as "" against
                        // every other live worker's Email, and refuses this save with
                        // EmailIsAlreadyInUse whenever a SECOND live worker also has Email
                        // == "" - the exact null/empty-email population this method must
                        // stay editable for. The substituted, per-worker-unique synthetic
                        // address can never collide this way.
                        // A phone-only worker has no address to collide; its number is checked below.
                        if (phoneLogin == null && !keepLoginAsIs && sdkDbContext.Workers.Any(x => x.Email == deviceUserModel.WorkerEmail && x.MicrotingUid != siteDto.WorkerUid && x.WorkflowState != Constants.WorkflowStates.Removed))
                        {
                            // this email is already in use
                            return new OperationDataResult<int>(false, EmailIsAlreadyInUseKey);
                        }

                        // Resolve the worker's own login with a NON-mutating, null-safe
                        // lookup - see FindLoginWithoutSideEffectsAsync for why
                        // GetByUsernameAsync cannot be used here: a null oldEmail is a
                        // real population (core's own DeviceUsersService seeded it that
                        // way before eform-angular-frontend commit 36f3a82c8), and
                        // FindByNameAsync throws ArgumentNullException on null - a tag
                        // change, a reconciliation deployment or a login rename must
                        // never happen ahead of the checks below finding a reason to
                        // refuse the whole save either way.
                        // A worker stored before the e-mail cleanup can still carry invisible
                        // characters while its login uses the visible address; the lookup tries
                        // the clean address too, so the save links to it instead of refusing the
                        // clean address as already in use.
                        // A worker stored without an address (phone-only) is found by its stored number.
                        var user = await FindLoginByStoredAddressAsync(userManager, worker.Email)
                            .ConfigureAwait(false);

                        // `user` is nulled below whenever login work is skipped - for a
                        // login this plugin does not manage, and for one whose address is
                        // invalid but unchanged. Account state still has to follow the
                        // resignation onto it, so keep the pre-existing account here.
                        // A login resolved by a number this worker shares is not known to be its own: left alone.
                        var existingLogin = keepLoginAsIs ? null : user;

                        // This plugin writes only to logins it manages - see
                        // IsPluginManagedLoginAsync. A worker linked to any other
                        // account still saves its own fields, but the account's
                        // name, locale, address and groups are never touched.
                        var skipLoginWork = keepLoginAsIs || (user != null
                            && !await IsPluginManagedLoginAsync(userManager, baseDbContext, user).ConfigureAwait(false));
                        // Blank and null are the same "no address" (a phone-only worker stores null).
                        var emailChanged = !string.Equals(oldEmail ?? "", deviceUserModel.WorkerEmail ?? "",
                            StringComparison.OrdinalIgnoreCase);
                        if (skipLoginWork)
                        {
                            // That account never follows the worker, so the worker's
                            // address cannot move away from it either: refuse the
                            // change before any write.
                            if (emailChanged)
                            {
                                logger.LogWarning(
                                    "[UpdateDeviceUser] refusing to change the address {Email} of a worker linked to an account this plugin does not manage",
                                    oldEmail);
                                return new OperationDataResult<int>(false, EmailIsAlreadyInUseKey);
                            }

                            // Nor can its phone-only user name follow a new number.
                            if (phoneLogin != null && phoneChanged)
                            {
                                logger.LogWarning(
                                    "[UpdateDeviceUser] refusing to change the number of login {UserId}, which this plugin does not manage",
                                    user!.Id);
                                return new OperationDataResult<int>(false, PhoneIsAlreadyInUseKey);
                            }

                            // The worker still stores the synthetic address below: never one another worker stores.
                            if (phoneLogin != null
                                && await SyntheticStoredByAnotherWorkerAsync(sdkDbContext, phoneLogin, worker.Id)
                                    .ConfigureAwait(false))
                            {
                                return new OperationDataResult<int>(false, PhoneIsAlreadyInUseKey);
                            }

                            if (!keepLoginAsIs)
                            {
                                logger.LogWarning(
                                    "[UpdateDeviceUser] the login resolved for {Email} is not managed by this plugin - saving the worker's own fields, skipping all login/group work for it",
                                    oldEmail);
                            }
                            user = null;
                        }
                        else if (phoneLogin != null)
                        {
                            // The phone-only counterpart of the address validation below, before any write.
                            var phoneRefusal = await PhoneOnlyLoginRefusalAsync(userManager, sdkDbContext,
                                deviceUserModel.PhoneNumber, user?.Id ?? 0, worker.Id, DeviceUserCouldNotBeUpdatedKey)
                                .ConfigureAwait(false);
                            if (phoneRefusal != null)
                            {
                                logger.LogWarning("[UpdateDeviceUser] refusing the phone-only login of worker {WorkerId}: {Reason}",
                                    worker.Id, phoneRefusal);
                                return new OperationDataResult<int>(false, phoneRefusal);
                            }
                        }
                        else
                        {
                            // Validate the FINAL target address before any SDK or Identity
                            // write. The SDK-worker check above only sees other SDK
                            // workers, never AspNetUsers, so an address already owned by
                            // an admin or a backend user sails through it untouched - and
                            // once core.SiteUpdate/worker.Update below have run, there is
                            // no clean way to roll the SDK side back if Identity then
                            // refuses. Validating first means a refusal leaves the worker,
                            // its SDK site and its login exactly as they were.
                            var emailValidation = await ValidateCandidateEmailAsync(
                                userManager, deviceUserModel.WorkerEmail, user?.Id ?? 0).ConfigureAwait(false);
                            if (!emailValidation.Succeeded)
                            {
                                // A collision is always refused. A FORMAT refusal (e.g.
                                // non-ASCII) is refused only when the address is actually
                                // CHANGING: production already holds rows this validation
                                // would refuse to create - a Danish customer base's
                                // æøå addresses among them - and an unchanged address must
                                // not turn every other edit (rename, resign, PIN, tags) into
                                // a hard failure for a worker whose address was simply never
                                // validated when it was first saved.
                                if (IsEmailCollision(emailValidation) || emailChanged)
                                {
                                    logger.LogWarning(
                                        "[UpdateDeviceUser] refusing to save email={Email}: {Errors}",
                                        deviceUserModel.WorkerEmail,
                                        string.Join(",", emailValidation.Errors.Select(e => e.Description)));
                                    return new OperationDataResult<int>(false, EmailRefusalErrorKey(emailValidation, DeviceUserCouldNotBeUpdatedKey));
                                }

                                // Format failure, address UNCHANGED: leave the login
                                // alone, but let every other field on the worker save.
                                // Any WebAccessEnabled/ArchiveEnabled flag change requested
                                // in this same save is dropped along with it - the group
                                // sync further down only runs when `user` is non-null.
                                logger.LogWarning(
                                    "[UpdateDeviceUser] {Email} is invalid but unchanged - saving the worker's other fields, skipping login work and any requested group/flag changes",
                                    deviceUserModel.WorkerEmail);
                                user = null;
                                skipLoginWork = true;
                            }
                        }

                        // Leder rules (D-L12, H2), asked before any write below, so a refusal leaves the
                        // worker, its tags and its login exactly as they were. The flag belongs to the site (D-L15).
                        // Compared like the lookup above (the sanitized old address), so an address that only
                        // needed the sanitizer fallback is not a change. A switch between two unlisted addresses (blank
                        // and the generated placeholder) is none either: no login can change hands. A login whose
                        // UserName differs from its Email is renamed by the login work below, which only an admin may
                        // do to a Leder (H2).
                        var oldCleanEmail = WorkerEmailSanitizer.Clean(oldEmail);
                        var lederAddressChanged =
                            (LederSaveRules.IsListedLoginAddress(oldCleanEmail)
                             || LederSaveRules.IsListedLoginAddress(deviceUserModel.WorkerEmail))
                            && !string.Equals(oldCleanEmail, deviceUserModel.WorkerEmail, StringComparison.OrdinalIgnoreCase);
                        // Against the shape the login gets below: the address, or (phone-only) the number.
                        var loginRenamed = user != null && ShapeRenames(user, deviceUserModel.WorkerEmail, phoneLogin);
                        // The lookups only matter to a real caller, and H2 binds non-admins only.
                        var workerIsLeder = false;
                        if (lederCaller is { IsAdmin: false })
                        {
                            // The flag is per site, but the e-mail and the login belong to the SDK worker, which can
                            // work on several sites: any flagged site counts, whichever site the edit came through.
                            workerIsLeder = await WorkerHasLederSiteAsync(backendConfigurationPnDbContext, sdkDbContext,
                                worker.Id, site.Id).ConfigureAwait(false);
                            // The login found for this address can be another worker's Leder login (its UserName
                            // drifted from its Email): renaming it is a change of that Leder's login too.
                            if (!workerIsLeder && loginRenamed)
                            {
                                workerIsLeder = await LoginHasLederSiteAsync(backendConfigurationPnDbContext,
                                    sdkDbContext, user?.Email).ConfigureAwait(false);
                            }
                        }
                        IReadOnlyCollection<int> liveStoredTagIds = lederCaller == null || lederCaller.IsAdmin || lederCaller.IsLederOrAdmin
                            ? Array.Empty<int>()
                            : await LiveSiteTagIdsAsync(sdkDbContext, site.Id).ConfigureAwait(false);
                        var lederRefusal = LederSaveRules.UpdateRefusal(lederCaller, deviceUserModel,
                            liveStoredTagIds, workerIsLeder, lederAddressChanged || loginRenamed);
                        if (lederRefusal != null)
                        {
                            logger.LogWarning("[UpdateDeviceUser] refused for site {SiteId} by user {UserId}: {Reason}",
                                site.Id, lederCaller?.UserId, lederRefusal);
                            return new OperationResult(false, lederRefusal);
                        }

                        var lederChange = LederSaveRules.FlagChange(lederCaller, deviceUserModel);

                        // Authoritative backend block: a worker still effectively assigned to an
                        // active event (explicitly or via a worker tag) cannot be resigned.
                        // Computed from the REQUESTED tag set (deviceUserModel.Tags) and run
                        // before every write below it - the SiteTag delete/create, the
                        // reconciliation dispatch, core.SiteUpdate and worker.Update - so a
                        // refusal here leaves the worker's email, tags and login exactly as
                        // they were, instead of refusing only after the SDK side has already
                        // moved to the new state (the email/login split).
                        if (deviceUserModel.Resigned && !worker.Resigned)
                        {
                            var stillAssigned = await ActiveEventsAssignedTo(
                                    backendConfigurationPnDbContext, site.Id, deviceUserModel.Tags)
                                .AnyAsync();

                            if (stillAssigned)
                            {
                                return new OperationResult(false, "WorkerStillAssignedToEventsCannotResign");
                            }
                        }

                        var forRemove = siteTagIds
                            .Where(x => !deviceUserModel.Tags.Contains(x))
                            .ToList();

                        foreach (var tagIdForRemove in forRemove)
                        {
                            var siteTag = await sdkDbContext.SiteTags
                                .Where(x => x.TagId == tagIdForRemove)
                                .Where(x => x.SiteId == site.Id)
                                .FirstOrDefaultAsync();

                            if (siteTag != null)
                            {
                                await siteTag.Delete(sdkDbContext);
                            }
                        }

                        var forCreate = deviceUserModel.Tags
                            .Where(x => !siteTagIds.Contains(x))
                            .ToList();

                        foreach (var tagIdForCreate in forCreate)
                        {
                            var siteTag = new SiteTag
                            {
                                TagId = tagIdForCreate,
                                SiteId = site.Id
                            };

                            await siteTag.Create(sdkDbContext);
                        }

                        // Read before SiteUpdate writes the new language.
                        var languageChanged = site.LanguageId != language.Id;

                        // What the SDK worker stores: a phone-only worker stores its login's synthetic address, so the
                        // gRPC and time-planning joins on Worker.Email == EformUser.Email find it. A save that leaves
                        // the login side alone keeps the stored value.
                        var sdkEmail = keepLoginAsIs ? worker.Email
                            : phoneLogin != null ? PhoneOnlyLogin.SyntheticEmail(phoneLogin)
                            : deviceUserModel.WorkerEmail;
                        var isUpdated = await core.SiteUpdate(deviceUserModel.SiteMicrotingUid, fullName, deviceUserModel.UserFirstName,
                            deviceUserModel.UserLastName, sdkEmail, deviceUserModel.LanguageCode).ConfigureAwait(false);


                        if (deviceUserModel.PinCode != "****") {
                            worker.PinCode = deviceUserModel.PinCode;
                        }
                        worker.EmployeeNo = deviceUserModel.EmployeeNo;
                        worker.Email = sdkEmail;
                        // Read before it is overwritten: decides whether the login user's phone follows.
                        var previousWorkerPhone = worker.PhoneNumber;
                        worker.PhoneNumber = deviceUserModel.PhoneNumber;
                        worker.Resigned = deviceUserModel.Resigned;
                        worker.ResignedAtDate = deviceUserModel.ResignedAtDate;
                        await worker.Update(sdkDbContext).ConfigureAwait(false);
                        workerSaved?.Invoke(site.Id);

                        // Account state follows the resignation. Resigned itself is only
                        // a visibility flag - no authentication code reads it - so without
                        // this a resigned worker keeps a login that still signs in.
                        if (existingLogin != null && skipLoginWork)
                        {
                            // skipLoginWork protects the account's name, locale and groups,
                            // either because this plugin does not manage it or because its
                            // address is invalid but unchanged. Whether it can sign in at all
                            // is a different question, and a resigned admin is the account you
                            // least want left open. ExecuteUpdate writes exactly this one
                            // column: UpdateAsync would re-run the address validation that
                            // caused the skip in the invalid-address case, and fail.
                            var isActive = !deviceUserModel.Resigned;
                            await baseDbContext.Users
                                .Where(x => x.Id == existingLogin.Id)
                                .ExecuteUpdateAsync(x => x.SetProperty(u => u.IsActive, isActive))
                                .ConfigureAwait(false);
                            if (!isActive) loginDeactivated?.Invoke(existingLogin.Id);
                            logger.LogWarning(
                                "[UpdateDeviceUser] wrote IsActive={IsActive} on {Email} while skipping the rest of its login work",
                                isActive, oldEmail);
                        }

                        if (skipLoginWork)
                        {
                            // Neither branch below runs: `user` stays null, so every
                            // group-sync guard further down (`user != null && ...`)
                            // skips too.
                        }
                        else if (user != null)
                        {
                            user.FirstName = deviceUserModel.UserFirstName;
                            user.LastName = deviceUserModel.UserLastName;
                            var userPhone = UserPhoneToWrite(previousWorkerPhone, deviceUserModel.PhoneNumber,
                                user.PhoneNumber);
                            if (userPhone != null)
                            {
                                user.PhoneNumber = userPhone;
                            }
                            // After the phone: a phone-only login's number is its user name.
                            ApplyLoginShape(user, deviceUserModel.WorkerEmail, phoneLogin);
                            user.Locale = language.LanguageCode;
                            user.IsActive = !deviceUserModel.Resigned;
                            var result = await userManager.UpdateAsync(user);
                            if (!result.Succeeded)
                            {
                                // Second line of defence in case ValidateCandidateEmailAsync
                                // above raced with another request: (1) UpdateAsync validates
                                // before it saves, so nothing was written for this call, but
                                // the property assignments above already happened on the
                                // TRACKED entity, so EF's change tracker keeps them as pending
                                // Modified values regardless - Reload discards those pending
                                // values, so a later SaveChangesAsync on this context cannot
                                // flush them onto this account. Unlike the up-front refusal,
                                // core.SiteUpdate/worker.Update above have ALREADY run by this
                                // point, so the SDK side already holds the new address - report
                                // failure rather than falling through to the success return
                                // below, so the caller is not told the save succeeded while the
                                // login side of it did not.
                                logger.LogError(
                                    "[UpdateDeviceUser] UpdateAsync failed for email={Email}: {Errors}",
                                    deviceUserModel.WorkerEmail,
                                    string.Join(",", result.Errors.Select(e => e.Description)));
                                await baseDbContext.Entry(user).ReloadAsync().ConfigureAwait(false);
                                return new OperationDataResult<int>(false, EmailRefusalErrorKey(result,
                                    DeviceUserCouldNotBeUpdatedKey, phoneOnly: phoneLogin != null));
                            }

                            if (!user.IsActive) loginDeactivated?.Invoke(user.Id);
                        }
                        else
                        {
                            // Any worker carrying an email gets a login, so an admin can set a
                            // password for them from property-workers. Synthetic
                            // user_{id}_{site}@microting.invalid addresses count: the address is
                            // a credential, not a mailbox. A phone-only worker gets the phone-only shape.
                            if (!string.IsNullOrEmpty(deviceUserModel.WorkerEmail) || phoneLogin != null)
                            {
                                user = new EformUser
                                {
                                    FirstName = deviceUserModel.UserFirstName.Trim(),
                                    LastName = deviceUserModel.UserLastName.Trim(),
                                    PhoneNumber = NormalizedUserPhone(deviceUserModel.PhoneNumber),
                                    Locale = deviceUserModel.LanguageCode,
                                    EmailConfirmed = true,
                                    // A worker can be resigned in the same save that first
                                    // gives them a login; it must not arrive enabled.
                                    IsActive = !deviceUserModel.Resigned,
                                    TwoFactorEnabled = false,
                                    IsGoogleAuthenticatorEnabled = false,
                                    TimeZone = "Europe/Copenhagen",
                                    Formats = "de-DE"
                                };
                                ApplyLoginShape(user, deviceUserModel.WorkerEmail, phoneLogin);

                                // No password on purpose: the single-argument overload leaves
                                // PasswordHash null, so CheckPasswordAsync fails and the account
                                // cannot be signed into until an admin sets one. A password literal
                                // here would be the same on every deployment, so none is ever set.
                                var result = await userManager.CreateAsync(user).ConfigureAwait(false);
                                if (result.Succeeded)
                                {
                                    await userManager.AddToRoleAsync(user, EformRole.User);
                                }
                                else
                                {
                                    // Identity validates BEFORE it hits the store, so a rejected
                                    // create leaves `user` non-null with Id still 0. Every guard
                                    // downstream keys off `user != null`, including the
                                    // unconditional EnsureFallbackSecurityGroupAsync, and a
                                    // SecurityGroupUser with EformUserId 0 violates the FK to
                                    // EformUser. Dropping the reference means "no login, worker
                                    // still saved" for the inputs Identity refuses: a non-ASCII
                                    // local part (the default AllowedUserNameCharacters is
                                    // untouched by this app) and a duplicate address under
                                    // RequireUniqueEmail.
                                    Console.WriteLine(
                                        $"[UpdateDeviceUser] CreateAsync failed for email={deviceUserModel.WorkerEmail} errors={string.Join(",", result.Errors.Select(e => e.Description))}");
                                    user = null;
                                }
                            }
                        }

                        // The calendar follow-up of this save: reconcile the events of a changed worker tag
                        // and, when the language changed, fill this worker's missing task translations
                        // (#1384). The LAST step of every successful path - after SiteUpdate, so the
                        // filler reads the new language, and after the login writes, so a failure here
                        // cannot leave them half done. It never fails the save. A failure is NOT retried
                        // by this worker's next save (the tags and language are stored by then, so that
                        // save sees no change); the affected events catch up when they are next
                        // reconciled - a calendar save of the event or a later tag change of its team.
                        // Before #1384 a throwing reconcile failed the save after the tags were written,
                        // with the same gap.
                        var changedTagIds = forRemove.Concat(forCreate).Distinct().ToList();
                        async Task SyncCalendarAsync()
                        {
                            try
                            {
                                await SyncCalendarAfterDeviceUserUpdateAsync(reconciliationService, translationFiller,
                                    backendConfigurationPnDbContext, site.Id, changedTagIds, deviceUserModel.Tags,
                                    languageChanged ? language : null).ConfigureAwait(false);
                            }
                            catch (Exception e)
                            {
                                logger.LogWarning(e,
                                    "[UpdateDeviceUser] calendar follow-up failed for site {SiteId}; its events catch up on their next reconcile",
                                    site.Id);
                            }
                        }

                        if (isUpdated)
                        {
                            if (deviceUserModel.TaskManagementEnabled == true)
                            {
                                var tasksAssigned = await backendConfigurationPnDbContext.WorkorderCases
                                    .Where(x => x.LastAssignedToName == siteDto.SiteName)
                                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                    .ToListAsync().ConfigureAwait(false);
                                foreach (var taskAssigned in tasksAssigned)
                                {
                                    taskAssigned.LastAssignedToName = fullName;
                                    await taskAssigned.Update(backendConfigurationPnDbContext).ConfigureAwait(false);
                                }
                                var createdByTasks = await backendConfigurationPnDbContext.WorkorderCases
                                    .Where(x => x.CreatedByName == siteDto.SiteName)
                                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                    .ToListAsync().ConfigureAwait(false);
                                foreach (var createdByTask in createdByTasks)
                                {
                                    createdByTask.CreatedByName = fullName;
                                    await createdByTask.Update(backendConfigurationPnDbContext).ConfigureAwait(false);
                                }
                            }

                            var propertyWorkers = await backendConfigurationPnDbContext.PropertyWorkers
                                .Where(x => x.WorkerId == site.Id)
                                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                .ToListAsync().ConfigureAwait(false);

                            int? propertyId = null;
                            foreach (var propertyWorker in propertyWorkers)
                            {
                                if (propertyWorker.EntityItemId != null)
                                {
                                    var et = sdkDbContext.EntityItems.Single(x => x.Id == propertyWorker.EntityItemId);
                                    await core.EntityItemUpdate((int)propertyWorker.EntityItemId, fullName, "", et.EntityItemUid,
                                        et.DisplayIndex).ConfigureAwait(false);
                                }
                                propertyId = propertyWorker.PropertyId;
                                propertyWorker.TaskManagementEnabled = deviceUserModel.TaskManagementEnabled;
                                await propertyWorker.Update(backendConfigurationPnDbContext);
                            }

                            if (propertyId != null)
                            {
                                var property = await backendConfigurationPnDbContext.Properties.SingleAsync(x => x.Id == propertyId).ConfigureAwait(false);

                                var entityItems = await sdkDbContext.EntityItems
                                    .Where(x => x.EntityGroupId == property.EntitySelectListDeviceUsers)
                                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                    .OrderBy(x => x.Name)
                                    .AsNoTracking()
                                    .ToListAsync().ConfigureAwait(false);

                                int entityItemIncrementer = 0;
                                foreach (var entityItem in entityItems)
                                {
                                    await core.EntityItemUpdate(entityItem.Id, entityItem.Name, entityItem.Description,
                                        entityItem.EntityItemUid, entityItemIncrementer).ConfigureAwait(false);
                                    entityItemIncrementer++;
                                }
                            }

                            var assignment = await timePlanningDbContext.AssignedSites.FirstOrDefaultAsync(x =>
                                x.SiteId == siteDto.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed).ConfigureAwait(false);
                            if (assignment != null)
                            {
                                assignment.Resigned = deviceUserModel.Resigned;
                                // A site that is not resigned has no resignation date (nullable since TimePlanningBase 10.0.67).
                                assignment.ResignedAtDate = deviceUserModel.Resigned ? deviceUserModel.ResignedAtDate : null;
                                await assignment.Update(timePlanningDbContext).ConfigureAwait(false);
                            }
                        }

                        // find all PlanningCases where the DoneByUserId is the same as the worker.Id and update the DoneByUserName to the new name
                        var planningCases = await itemsPlanningPnDbContext.PlanningCases
                            .Where(x => x.DoneByUserId == worker.Id)
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .Where(x => x.Status == 100)
                            .ToListAsync().ConfigureAwait(false);
                        foreach (var planningCase in planningCases)
                        {
                            planningCase.DoneByUserName = fullName;
                            await planningCase.Update(itemsPlanningPnDbContext).ConfigureAwait(false);
                        }

                        // find all PlanningCaseSites where the DoneByUserId is the same as the SiteId and update the DoneByUserName to the new name
                        var planningCaseSites = await itemsPlanningPnDbContext.PlanningCaseSites
                            .Where(x => x.DoneByUserId == worker.Id)
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .Where(x => x.Status == 100)
                            .ToListAsync().ConfigureAwait(false);
                        foreach (var planningCaseSite in planningCaseSites)
                        {
                            planningCaseSite.DoneByUserName = fullName;
                            await planningCaseSite.Update(itemsPlanningPnDbContext).ConfigureAwait(false);
                        }

                        if (user != null && user.Id != 1)
                        {
                            var securityGroupUserWebAccess = await baseDbContext.SecurityGroupUsers
                                .Include(x => x.SecurityGroup)
                                .Where(x => x.EformUserId == user!.Id)
                                .Where(x => x.SecurityGroup.Name == "eForm users")
                                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                .FirstOrDefaultAsync().ConfigureAwait(false);
                            if (deviceUserModel.WebAccessEnabled == false && securityGroupUserWebAccess != null)
                            {
                                var forDelete =
                                    await baseDbContext.SecurityGroupUsers.FirstAsync(x =>
                                        x.Id == securityGroupUserWebAccess.Id);
                                baseDbContext.SecurityGroupUsers.RemoveRange(forDelete);
                                await baseDbContext.SaveChangesAsync().ConfigureAwait(false);

                            }

                            if (deviceUserModel.WebAccessEnabled && securityGroupUserWebAccess == null)
                            {
                                var newSecurityGroupUser = new SecurityGroupUser
                                {
                                    EformUserId = user!.Id,
                                    SecurityGroupId = await GetOrCreateSecurityGroupId(baseDbContext, "eForm users")
                                };
                                baseDbContext.SecurityGroupUsers.Add(newSecurityGroupUser);
                                await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
                            }

                            var securityGroupUserArchive = await baseDbContext.SecurityGroupUsers
                                .Include(x => x.SecurityGroup)
                                .Where(x => x.EformUserId == user!.Id)
                                .Where(x => x.SecurityGroup.Name == "Kun arkiv")
                                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                .FirstOrDefaultAsync().ConfigureAwait(false);
                            if (deviceUserModel.ArchiveEnabled == false && securityGroupUserArchive != null)
                            {
                                var forDelete =
                                    await baseDbContext.SecurityGroupUsers.FirstAsync(x =>
                                        x.Id == securityGroupUserArchive.Id);
                                baseDbContext.SecurityGroupUsers.RemoveRange(forDelete);
                                await baseDbContext.SaveChangesAsync().ConfigureAwait(false);

                            }

                            if (deviceUserModel.ArchiveEnabled && securityGroupUserArchive == null)
                            {
                                var newSecurityGroupUser = new SecurityGroupUser
                                {
                                    EformUserId = user!.Id,
                                    SecurityGroupId = await GetOrCreateSecurityGroupId(baseDbContext, "Kun arkiv",
                                        backendConfigurationDbContext: backendConfigurationPnDbContext)
                                };
                                baseDbContext.SecurityGroupUsers.Add(newSecurityGroupUser);
                                await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
                            }
                        }
                        // The Leder flag of the worker's site (D-L15), after the login block.
                        await ApplyLederChangeAsync(backendConfigurationPnDbContext, lederCaller, lederChange, site.Id,
                            logger).ConfigureAwait(false);

                        if (deviceUserModel.TimeRegistrationEnabled == false && timePlanningDbContext.AssignedSites.Any(x => x.SiteId == siteDto.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed))
                        {
                            var assignmentForDeletes = await timePlanningDbContext.AssignedSites.Where(x =>
                                x.SiteId == siteDto.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed).ToListAsync().ConfigureAwait(false);

                            foreach (var assignmentForDelete in assignmentForDeletes)
                            {
                                await assignmentForDelete.Delete(timePlanningDbContext).ConfigureAwait(false);
                            }

                            if (user != null && user.Id != 1)
                            {
                                var securityGroupUserTime = await baseDbContext.SecurityGroupUsers
                                    .Include(x => x.SecurityGroup)
                                    .Where(x => x.EformUserId == user!.Id)
                                    .Where(x => x.SecurityGroup.Name == "Kun tid")
                                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                    .FirstOrDefaultAsync().ConfigureAwait(false);

                                if (securityGroupUserTime != null)
                                {
                                    var forDelete =
                                        await baseDbContext.SecurityGroupUsers.FirstAsync(x =>
                                            x.Id == securityGroupUserTime.Id);
                                    baseDbContext.SecurityGroupUsers.RemoveRange(forDelete);
                                    await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
                                }
                            }
                        }
                        else
                        {
                            // Time-registration settings belong to the worker and save
                            // whether or not this plugin manages its login - only the
                            // "Kun tid" membership below needs a managed login, since
                            // that is a login-side grant, not a worker field.
                            if (deviceUserModel.TimeRegistrationEnabled == true)
                            {
                                if (user != null && user.Id != 1)
                                {
                                    var securityGroupUserTime = await baseDbContext.SecurityGroupUsers
                                        .Include(x => x.SecurityGroup)
                                        .Where(x => x.EformUserId == user!.Id)
                                        .Where(x => x.SecurityGroup.Name == "Kun tid")
                                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                        .FirstOrDefaultAsync().ConfigureAwait(false);
                                    if (deviceUserModel.EnableMobileAccess)
                                    {
                                        if (securityGroupUserTime == null)
                                        {
                                            var newSecurityGroupUser = new SecurityGroupUser
                                            {
                                                EformUserId = user!.Id,
                                                SecurityGroupId = await GetOrCreateSecurityGroupId(baseDbContext, "Kun tid",
                                                    timePlanningDbContext, backendConfigurationPnDbContext)
                                            };
                                            baseDbContext.SecurityGroupUsers.Add(newSecurityGroupUser);
                                            await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
                                        }
                                    }
                                    else
                                    {
                                        if (securityGroupUserTime != null)
                                        {
                                            var forDelete = await baseDbContext.SecurityGroupUsers.FirstAsync(x => x.Id == securityGroupUserTime.Id);
                                            baseDbContext.SecurityGroupUsers.RemoveRange(forDelete);
                                            await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
                                        }
                                    }
                                }
                                var assignments = await timePlanningDbContext.AssignedSites.Where(x =>
                                    x.SiteId == siteDto.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed).ToListAsync().ConfigureAwait(false);

                                if (assignments.Count != 0)
                                {
                                    await GoogleSheetHelper.PushToGoogleSheet(core, timePlanningDbContext, logger, oldSiteName, fullName).ConfigureAwait(false);
                                    assignments.First().EnableMobileAccess = deviceUserModel.EnableMobileAccess;
                                    assignments.First().StartMonday = deviceUserModel.StartMonday;
                                    assignments.First().EndMonday = deviceUserModel.EndMonday;
                                    assignments.First().BreakMonday = deviceUserModel.BreakMonday;
                                    assignments.First().StartTuesday = deviceUserModel.StartTuesday;
                                    assignments.First().EndTuesday = deviceUserModel.EndTuesday;
                                    assignments.First().BreakTuesday = deviceUserModel.BreakTuesday;
                                    assignments.First().StartWednesday = deviceUserModel.StartWednesday;
                                    assignments.First().EndWednesday = deviceUserModel.EndWednesday;
                                    assignments.First().BreakWednesday = deviceUserModel.BreakWednesday;
                                    assignments.First().StartThursday = deviceUserModel.StartThursday;
                                    assignments.First().EndThursday = deviceUserModel.EndThursday;
                                    assignments.First().BreakThursday = deviceUserModel.BreakThursday;
                                    assignments.First().StartFriday = deviceUserModel.StartFriday;
                                    assignments.First().EndFriday = deviceUserModel.EndFriday;
                                    assignments.First().BreakFriday = deviceUserModel.BreakFriday;
                                    assignments.First().StartSaturday = deviceUserModel.StartSaturday;
                                    assignments.First().EndSaturday = deviceUserModel.EndSaturday;
                                    assignments.First().BreakSaturday = deviceUserModel.BreakSaturday;
                                    assignments.First().StartSunday = deviceUserModel.StartSunday;
                                    assignments.First().EndSunday = deviceUserModel.EndSunday;
                                    assignments.First().BreakSunday = deviceUserModel.BreakSunday;
                                    // Time registration specific settings
                                    assignments.First().UseGoogleSheetAsDefault = deviceUserModel.UseGoogleSheetAsDefault ?? false;
                                    assignments.First().UseOnlyPlanHours = deviceUserModel.UseOnlyPlanHours ?? false;
                                    assignments.First().AutoBreakCalculationActive = deviceUserModel.AutoBreakCalculationActive ?? false;
                                    assignments.First().AllowPersonalTimeRegistration = deviceUserModel.AllowPersonalTimeRegistration ?? false;
                                    assignments.First().AllowEditOfRegistrations = deviceUserModel.AllowEditOfRegistrations ?? false;
                                    assignments.First().UsePunchClock = deviceUserModel.UsePunchClock ?? false;
                                    assignments.First().UsePunchClockWithAllowRegisteringInHistory = deviceUserModel.UsePunchClockWithAllowRegisteringInHistory ?? false;
                                    assignments.First().OverMidnight = deviceUserModel.OverMidnight ?? false;
                                    assignments.First().AllowAcceptOfPlannedHours = deviceUserModel.AllowAcceptOfPlannedHours ?? false;
                                    assignments.First().DaysBackInTimeAllowedEditingEnabled = deviceUserModel.DaysBackInTimeAllowedEditingEnabled ?? false;
                                    assignments.First().DaysBackInTimeAllowedEditing = deviceUserModel.DaysBackInTimeAllowedEditing ?? 2;
                                    assignments.First().ThirdShiftActive = deviceUserModel.ThirdShiftActive ?? false;
                                    assignments.First().FourthShiftActive = deviceUserModel.FourthShiftActive ?? false;
                                    assignments.First().FifthShiftActive = deviceUserModel.FifthShiftActive ?? false;
                                    // Manager settings are only changed by administrators; for
                                    // anyone else the stored value stays as it is.
                                    if (await IsAdminAsync(baseDbContext, userId).ConfigureAwait(false))
                                    {
                                        assignments.First().IsManager = deviceUserModel.IsManager ?? false;
                                    }
                                    // PayRuleSetId intentionally not updated here — for existing sites it is owned
                                    // by TimePlanning's updateAssignedSite PUT. UseOneMinuteIntervals is never changed
                                    // from a settings save — create forces it on, the ops switch sets it with a
                                    // cut-over date (eform-angular-timeplanning-plugin #1740).
                                    // assignments.First().// ManagingTagIds = deviceUserModel.ManagingTagIds ?? [] // TODO: Handle ManagingTagIds separately; // TODO: Handle ManagingTagIds separately
                                    await assignments.First().Update(timePlanningDbContext).ConfigureAwait(false);
                                    // Runs after every flag-driven group sync above, so it sees the
                                    // final membership set and can apply "none unless another group".
                                    if (user != null)
                                    {
                                        await EnsureFallbackSecurityGroupAsync(baseDbContext, user.Id).ConfigureAwait(false);
                                    }
                                    await SyncCalendarAsync().ConfigureAwait(false);
                                    return new OperationDataResult<int>(true, siteDto.SiteId);
                                }

                                try
                                {
                                    // Disabling time registration soft-deletes the AssignedSite, so re-enabling it
                                    // lands here and mints a NEW row for a site that may already have years of
                                    // PlanRegistrations (they hang off SdkSitId, not AssignedSiteId, so they survive
                                    // the delete). A new row has no AssignedSiteVersions, so OneMinuteModeTimeline
                                    // would derive one-minute mode from the beginning of time and silently
                                    // reinterpret every pre-existing tick row. Carry the effective date across.
                                    var previousAssignment = await timePlanningDbContext.AssignedSites
                                        .AsNoTracking()
                                        .Where(x => x.SiteId == siteDto.SiteId)
                                        .OrderByDescending(x => x.Id)
                                        .FirstOrDefaultAsync().ConfigureAwait(false);

                                    DateTime? useOneMinuteIntervalsFrom;
                                    if (previousAssignment == null)
                                    {
                                        // Genuinely first setup: no earlier history to protect, so one-minute mode
                                        // holds all the way back.
                                        useOneMinuteIntervalsFrom = null;
                                    }
                                    else if (!previousAssignment.UseOneMinuteIntervals)
                                    {
                                        // The site was in 5-minute mode until now — the switch happens right here, so
                                        // everything registered before this instant keeps reading as 5-minute mode.
                                        useOneMinuteIntervalsFrom = DateTime.UtcNow;
                                    }
                                    else if (previousAssignment.UseOneMinuteIntervalsFrom != null)
                                    {
                                        // Already one-minute WITH a recorded effective date: carry it through unchanged.
                                        useOneMinuteIntervalsFrom = previousAssignment.UseOneMinuteIntervalsFrom;
                                    }
                                    else
                                    {
                                        // Legacy un-backfilled shape: one-minute mode with no stamp. Such a site's mode
                                        // history lives ONLY in the OLD row's AssignedSiteVersions, and those are keyed
                                        // to the old AssignedSiteId — they do NOT follow the site to the new row, so the
                                        // new row's timeline cannot see them. Recovering the transition date here is
                                        // what keeps the pre-switch history in 5-minute mode; carrying the NULL forward
                                        // would make the new timeline's _initialValue true and reinterpret all of it.
                                        var previousVersions = await timePlanningDbContext.AssignedSiteVersions
                                            .AsNoTracking()
                                            .Where(x => x.AssignedSiteId == previousAssignment.Id)
                                            // Only the trail as it stood while the site was LIVE. Disabling time
                                            // registration soft-deletes the row through PnBase.Delete, which writes a
                                            // version row (WorkflowState = removed) copying the CURRENT flag. For a
                                            // site flipped to true outside the audited path, that removal row would be
                                            // the first to record true and pass the DISABLE date off as the switch —
                                            // turning everything registered between the last live save and the disable
                                            // into 5-minute mode, where the old row's own timeline had read one-minute.
                                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                            .OrderBy(x => x.Id)
                                            // UpdatedAt is the version row's save time; CreatedAt (a copy of the base
                                            // entity's creation time) is the stand-in for legacy rows without one.
                                            .Select(x => new { x.UseOneMinuteIntervals, x.UpdatedAt, x.CreatedAt })
                                            .ToListAsync().ConfigureAwait(false);

                                        if (previousVersions.Count == 0 || previousVersions[0].UseOneMinuteIntervals)
                                        {
                                            // No live version rows at all: OneMinuteModeTimeline falls back to the current
                                            // flag, which was true. Earliest version row already true: its
                                            // _initialValue rule makes one-minute hold from the beginning of time.
                                            // Either way there is no transition to record.
                                            useOneMinuteIntervalsFrom = null;
                                        }
                                        else
                                        {
                                            // The false→true transition is the first version row carrying true. When
                                            // the trail never records it, the flag was flipped outside the audited
                                            // path, and the last audited save is the earliest possible flip point —
                                            // the same divergence correction OneMinuteModeTimeline applies.
                                            var transition = previousVersions.FirstOrDefault(x => x.UseOneMinuteIntervals)
                                                             ?? previousVersions[^1];
                                            useOneMinuteIntervalsFrom = transition.UpdatedAt ?? transition.CreatedAt;
                                        }
                                    }

                                    // Manager settings are only changed by administrators; for
                                    // anyone else the previously stored value is carried across.
                                    var isManager = await IsAdminAsync(baseDbContext, userId).ConfigureAwait(false)
                                        ? deviceUserModel.IsManager ?? false
                                        : previousAssignment?.IsManager ?? false;
                                    var assignmentSite = new AssignedSite
                                    {
                                        SiteId = siteDto.SiteId,
                                        CreatedByUserId = userId,
                                        UpdatedByUserId = userId,
                                        EnableMobileAccess = deviceUserModel.EnableMobileAccess,
                                        StartMonday = deviceUserModel.StartMonday,
                                        EndMonday = deviceUserModel.EndMonday,
                                        BreakMonday = deviceUserModel.BreakMonday,
                                        StartTuesday = deviceUserModel.StartTuesday,
                                        EndTuesday = deviceUserModel.EndTuesday,
                                        BreakTuesday = deviceUserModel.BreakTuesday,
                                        StartWednesday = deviceUserModel.StartWednesday,
                                        EndWednesday = deviceUserModel.EndWednesday,
                                        BreakWednesday = deviceUserModel.BreakWednesday,
                                        StartThursday = deviceUserModel.StartThursday,
                                        EndThursday = deviceUserModel.EndThursday,
                                        BreakThursday = deviceUserModel.BreakThursday,
                                        StartFriday = deviceUserModel.StartFriday,
                                        EndFriday = deviceUserModel.EndFriday,
                                        BreakFriday = deviceUserModel.BreakFriday,
                                        StartSaturday = deviceUserModel.StartSaturday,
                                        EndSaturday = deviceUserModel.EndSaturday,
                                        BreakSaturday = deviceUserModel.BreakSaturday,
                                        StartSunday = deviceUserModel.StartSunday,
                                        EndSunday = deviceUserModel.EndSunday,
                                        BreakSunday = deviceUserModel.BreakSunday,
                                        // Time registration specific settings
                                        UseGoogleSheetAsDefault = deviceUserModel.UseGoogleSheetAsDefault ?? false,
                                        UseOnlyPlanHours = deviceUserModel.UseOnlyPlanHours ?? false,
                                        AutoBreakCalculationActive = deviceUserModel.AutoBreakCalculationActive ?? false,
                                        AllowPersonalTimeRegistration = deviceUserModel.AllowPersonalTimeRegistration ?? false,
                                        AllowEditOfRegistrations = deviceUserModel.AllowEditOfRegistrations ?? false,
                                        UsePunchClock = deviceUserModel.UsePunchClock ?? false,
                                        UsePunchClockWithAllowRegisteringInHistory = deviceUserModel.UsePunchClockWithAllowRegisteringInHistory ?? false,
                                        OverMidnight = deviceUserModel.OverMidnight ?? false,
                                        AllowAcceptOfPlannedHours = deviceUserModel.AllowAcceptOfPlannedHours ?? false,
                                        DaysBackInTimeAllowedEditingEnabled = deviceUserModel.DaysBackInTimeAllowedEditingEnabled ?? false,
                                        DaysBackInTimeAllowedEditing = deviceUserModel.DaysBackInTimeAllowedEditing ?? 2,
                                        ThirdShiftActive = deviceUserModel.ThirdShiftActive ?? false,
                                        FourthShiftActive = deviceUserModel.FourthShiftActive ?? false,
                                        FifthShiftActive = deviceUserModel.FifthShiftActive ?? false,
                                        IsManager = isManager,
                                        // Hardcoded: one-minute intervals are the standard for every new time registration
                                        // setup and the client's value is ignored (see DeviceUserModel.UseOneMinuteIntervals).
                                        // The effective date is the one carried across above.
                                        UseOneMinuteIntervals = true,
                                        UseOneMinuteIntervalsFrom = useOneMinuteIntervalsFrom,
                                        PayRuleSetId = deviceUserModel.PayRuleSetId
                                        // ManagingTagIds = deviceUserModel.ManagingTagIds ?? [] // TODO: Handle ManagingTagIds separately
                                    };
                                    await assignmentSite.Create(timePlanningDbContext).ConfigureAwait(false);
                                    await GoogleSheetHelper.PushToGoogleSheet(core, timePlanningDbContext, logger, oldSiteName, fullName).ConfigureAwait(false);
                                    // Runs after every flag-driven group sync above, so it sees the
                                    // final membership set and can apply "none unless another group".
                                    if (user != null)
                                    {
                                        await EnsureFallbackSecurityGroupAsync(baseDbContext, user.Id).ConfigureAwait(false);
                                    }
                                    await SyncCalendarAsync().ConfigureAwait(false);
                                    return new OperationDataResult<int>(true, siteDto.SiteId);
                                }
                                catch (Exception e)
                                {
                                    Console.WriteLine(e);
                                    // _logger.LogError(e.Message);
                                    return new OperationDataResult<int>(false, "");
                                }
                            }
                        }

                        // Runs after every flag-driven group sync above, so it sees the
                        // final membership set and can apply "none unless another group".
                        if (user != null)
                        {
                            await EnsureFallbackSecurityGroupAsync(baseDbContext, user.Id).ConfigureAwait(false);
                        }

                        if (isUpdated)
                        {
                            await SyncCalendarAsync().ConfigureAwait(false);
                        }

                        return isUpdated
                            ? new OperationResult(true, "DeviceUserUpdatedSuccessfully")
                            : new OperationResult(false,
                                "DeviceUserParamCouldNotBeUpdated");
                    }

                }

            }
            catch (Exception ex)
            {
                SentrySdk.CaptureException(ex);
                Console.WriteLine(ex.Message);
                return new OperationResult(false, DeviceUserCouldNotBeUpdatedKey);
            }
        }

        /// <summary>
        /// Held by CreateDeviceUser from its email and site-name checks until the new worker carries
        /// its email. Without it two requests arriving together (a double click on Save) both passed
        /// the checks and created two workers and sites. Released before the slower follow-up work
        /// (tag reconciliation, logins, Google Sheet), which a concurrent create need not wait for.
        /// In-process only: the plugin runs one process per tenant, and there is still no DB unique index.
        /// </summary>
        private static readonly SemaphoreSlim CreateDeviceUserLock = new(1, 1);

        public static async Task<OperationDataResult<int>> CreateDeviceUser(DeviceUserModel deviceUserModel, Core core,
            int userId, TimePlanningPnDbContext timePlanningDbContext, BaseDbContext baseDbContext,
            IUserService userService, UserManager<EformUser> userManager,
            Services.CalendarAssignmentReconciliation.ICalendarAssignmentReconciliationService? reconciliationService = null,
            ILogger? logger = null,
            LederCaller? lederCaller = null,
            BackendConfigurationPnDbContext? backendConfigurationPnDbContext = null)
        {
            // Optional so the existing callers keep compiling; the Google Sheet
            // push below is the only thing here that logs through it.
            logger ??= NullLogger.Instance;
            // The Leder flag lives in the plugin database (contract deviation 1): a caller without it is a programming error.
            if (lederCaller != null)
            {
                ArgumentNullException.ThrowIfNull(backendConfigurationPnDbContext);
            }
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            string siteName = null;
            // The address the created SDK worker holds (the synthetic one for a phone-only worker): what the orphan
            // cleanup matches a site-less worker by. Null/empty until SiteCreate is called, or for no address.
            string? createdWorkerEmail = null;
            if (deviceUserModel != null)
            {
                deviceUserModel.WorkerEmail = CleanWorkerEmail(deviceUserModel.WorkerEmail);
            }
            // Null-safe so a missing request body reaches the try below and is reported as DeviceUserCouldNotBeCreated.
            var hasWorkerEmail = !string.IsNullOrEmpty(deviceUserModel?.WorkerEmail);

            async Task CleanupOrphanSiteAsync()
            {
                if (string.IsNullOrEmpty(siteName))
                {
                    return;
                }
                try
                {
                    // SiteCreate may throw after committing the Site row but before the SiteWorker is
                    // created, leaving an active orphan Site that blocks re-creating this name. Match the
                    // orphan by name and only remove it when it has no active SiteWorker.
                    var orphanSite = await sdkDbContext.Sites
                        .FirstOrDefaultAsync(x => x.Name == siteName
                            && x.WorkflowState != Constants.WorkflowStates.Removed);
                    if (orphanSite == null)
                    {
                        return;
                    }
                    var siteHasActiveWorkerLink = await sdkDbContext.SiteWorkers
                        .AnyAsync(sw => sw.SiteId == orphanSite.Id
                            && sw.WorkflowState != Constants.WorkflowStates.Removed);
                    if (siteHasActiveWorkerLink)
                    {
                        return; // fully-formed worker, not an orphan — leave it intact
                    }
                    await orphanSite.Delete(sdkDbContext);

                    // Also remove a dangling Worker created for this site (no active SiteWorker link), matched by
                    // the address it was created with: the e-mail, or for a phone-only create the synthetic
                    // <digits>@phone.invalid address. The pre-SiteCreate checks guarantee no other live worker
                    // holds either (the e-mail check; the phone-only check refuses a synthetic address another
                    // worker stores), so a match here is the one just created. An empty address is exempt from
                    // those checks, so it identifies no single worker - never delete by it. If core.SiteCreate
                    // threw partway for an empty address, a live Worker row with no SiteWorker link therefore
                    // remains. It blocks no later create: an empty address is never checked against other workers.
                    if (string.IsNullOrEmpty(createdWorkerEmail))
                    {
                        return;
                    }
                    var orphanWorker = await sdkDbContext.Workers
                        .FirstOrDefaultAsync(x => x.Email == createdWorkerEmail
                            && x.WorkflowState != Constants.WorkflowStates.Removed);
                    if (orphanWorker != null)
                    {
                        var workerHasActiveLink = await sdkDbContext.SiteWorkers
                            .AnyAsync(sw => sw.WorkerId == orphanWorker.Id
                                && sw.WorkflowState != Constants.WorkflowStates.Removed);
                        if (!workerHasActiveLink)
                        {
                            await orphanWorker.Delete(sdkDbContext);
                        }
                    }
                }
                catch (Exception cleanupEx)
                {
                    SentrySdk.CaptureException(cleanupEx);
                    Console.WriteLine($"[CreateDeviceUser] orphan-site cleanup failed: {cleanupEx.Message}");
                }
            }

            var holdsCreateLock = false;
            try
            {
                await CreateDeviceUserLock.WaitAsync().ConfigureAwait(false);
                holdsCreateLock = true;
                // The phone-only checks below run under this same in-process lock as the e-mail checks, with no DB
                // unique index behind them: parity with stable's e-mail path (review M1, accepted as is).

                // A phone-only worker (no e-mail, a phone): its number becomes the login, so a number that
                // cannot be one, or is already one, refuses the create before any write (Rulings 11, 12).
                // The SDK worker stores the synthetic address (round 3, reverses that part of Ruling 10).
                var phoneLogin = PhoneOnlyLoginOf(deviceUserModel?.WorkerEmail, deviceUserModel?.PhoneNumber);
                // Spec D.18 "active", as an e-mail create adopts its address's login: an INACTIVE holder of the number
                // that this create may link to (MayLinkNewWorkerToLoginAsync) is adopted; an active one is refused.
                EformUser? phoneAdoptLogin = null;
                if (!hasWorkerEmail && !string.IsNullOrWhiteSpace(deviceUserModel?.PhoneNumber))
                {
                    if (phoneLogin != null)
                    {
                        var holder = await userManager.FindByNameAsync(phoneLogin).ConfigureAwait(false)
                                     ?? await userManager.FindByEmailAsync(PhoneOnlyLogin.SyntheticEmail(phoneLogin))
                                         .ConfigureAwait(false);
                        if (holder is { IsActive: false }
                            && await MayLinkNewWorkerToLoginAsync(userManager, baseDbContext, holder).ConfigureAwait(false))
                        {
                            phoneAdoptLogin = holder;
                        }
                    }

                    var phoneRefusal = await PhoneOnlyLoginRefusalAsync(userManager, sdkDbContext,
                        deviceUserModel.PhoneNumber, ownUserId: phoneAdoptLogin?.Id ?? 0, ownWorkerId: 0)
                        .ConfigureAwait(false);
                    if (phoneRefusal != null)
                    {
                        return new OperationDataResult<int>(false, phoneRefusal);
                    }

                    deviceUserModel.WorkerEmail = null;
                }

                // An empty address cannot collide, so only a real one is checked against other live workers.
                if (hasWorkerEmail
                    && sdkDbContext.Workers.AsNoTracking().Any(x =>
                        x.Email == deviceUserModel.WorkerEmail && x.WorkflowState != Constants.WorkflowStates.Removed))
                {
                    // this email is already in use
                    return new OperationDataResult<int>(false, EmailIsAlreadyInUseKey);
                }

                // Link a new worker only to an existing account outside admin whose
                // groups are all among none, Kun arkiv and Kun tid (or that has no
                // group) - see MayLinkNewWorkerToLoginAsync. An account in core's
                // default eForm users group is never linked. The lookup writes
                // nothing, and it runs before any SDK or Identity write, so a refusal
                // leaves nothing behind. The account it finds is the one linked
                // further down.
                var existingAccountForEmail =
                    await FindLoginWithoutSideEffectsAsync(userManager, deviceUserModel.WorkerEmail).ConfigureAwait(false)
                    ?? phoneAdoptLogin;
                if (existingAccountForEmail != null
                    && !await MayLinkNewWorkerToLoginAsync(userManager, baseDbContext, existingAccountForEmail).ConfigureAwait(false))
                {
                    Console.WriteLine(
                        $"[CreateDeviceUser] refusing to link a new worker to an account outside the linkable groups (none, Kun arkiv, Kun tid), email={deviceUserModel.WorkerEmail}");
                    return new OperationDataResult<int>(false, EmailIsAlreadyInUseKey);
                }

                // A non-race collision - account A's UserName is the target address while
                // account B's Email is - would otherwise only surface via
                // RefuseAdoptionAndCleanUpAsync AFTER core.SiteCreate, its SiteTags, the
                // reconciliation dispatch and worker.Update have all already run, leaving
                // cleanup to unwind every one of them. Catching it here, before any of
                // that, means a refusal leaves nothing to clean up. existingUserId is the
                // resolved account's own id (0 if none), so validation does not flag the
                // account against itself when the address is simply unchanged. (The
                // guard above already ruled out an account CreateDeviceUser may not
                // link to.) A worker created with no email at all (e.g.
                // TimeRegistrationEnabled with no login) gets no candidate check here -
                // there is no login for it to collide with, and Identity's own
                // UserValidator would otherwise refuse the empty username outright.
                //
                // Only a COLLISION refuses the whole create here - a FORMAT failure (e.g.
                // non-ASCII) must not, since CreateDeviceUser's own established behaviour
                // for one (see CreateDeviceUser_IdentityRejectsEmail_KeepsWorkerAndCreatesNoUser)
                // is to still save the worker and simply skip creating a login for it,
                // further down where CreateAsync itself refuses and clears `user`.
                if (hasWorkerEmail)
                {
                    var createValidation = await ValidateCandidateEmailAsync(
                        userManager, deviceUserModel.WorkerEmail, existingAccountForEmail?.Id ?? 0).ConfigureAwait(false);
                    if (!createValidation.Succeeded && IsEmailCollision(createValidation))
                    {
                        Console.WriteLine(
                            $"[CreateDeviceUser] refusing email={deviceUserModel.WorkerEmail}: {string.Join(",", createValidation.Errors.Select(e => e.Description))}");
                        return new OperationDataResult<int>(false, EmailRefusalErrorKey(createValidation, DeviceUserCouldNotBeCreatedKey));
                    }
                }

                // Leder rules (D-L12, H2), before core.SiteCreate or any other write. A new site has no flag, but the
                // login found for this address can be a Leder's login whose UserName drifted from its Email: linking
                // it renames it to this address (below), a change of that Leder's login only an admin may make (H2).
                var lederRefusal = LederSaveRules.CreateRefusal(lederCaller, deviceUserModel);
                if (lederRefusal == null
                    && lederCaller is { IsAdmin: false }
                    && existingAccountForEmail != null
                    && ShapeRenames(existingAccountForEmail, deviceUserModel.WorkerEmail, phoneLogin)
                    && await LoginHasLederSiteAsync(backendConfigurationPnDbContext!, sdkDbContext,
                        existingAccountForEmail.Email).ConfigureAwait(false))
                {
                    lederRefusal = LederMessages.LederLoginChangeRequiresAdmin;
                }
                if (lederRefusal != null)
                {
                    logger.LogWarning("[CreateDeviceUser] refused by user {UserId}: {Reason}", lederCaller?.UserId,
                        lederRefusal);
                    return new OperationDataResult<int>(false, lederRefusal);
                }

                var lederChange = LederSaveRules.FlagChange(lederCaller, deviceUserModel);

                deviceUserModel.UserFirstName = deviceUserModel.UserFirstName.Trim();
                deviceUserModel.UserLastName = deviceUserModel.UserLastName.Trim();
                // var result = await _deviceUsersService.Create(deviceUserModel);
                siteName = deviceUserModel.UserFirstName + " " + deviceUserModel.UserLastName;

                var site = await sdkDbContext.Sites.AsNoTracking().SingleOrDefaultAsync(x =>
                    x.Name == deviceUserModel.UserFirstName + " " + deviceUserModel.UserLastName &&
                    x.WorkflowState != Constants.WorkflowStates.Removed);

                if (site != null)
                {
                    return new OperationDataResult<int>(false, "TheEmployeeAlreadyExist");
                }

                // A phone-only worker stores its login's synthetic address (see UpdateDeviceUser's sdkEmail).
                var sdkEmail = phoneLogin != null ? PhoneOnlyLogin.SyntheticEmail(phoneLogin) : deviceUserModel.WorkerEmail;
                createdWorkerEmail = sdkEmail;
                var siteDto = await core.SiteCreate(siteName, deviceUserModel.UserFirstName,
                    deviceUserModel.UserLastName,
                    sdkEmail, deviceUserModel.LanguageCode).ConfigureAwait(false);

                site = await sdkDbContext.Sites.Where(x => x.MicrotingUid == siteDto.SiteId).FirstAsync()
                    .ConfigureAwait(false);

                var worker = await sdkDbContext.Workers.SingleAsync(x => x.MicrotingUid == siteDto.WorkerUid)
                    .ConfigureAwait(false);

                worker.EmployeeNo = deviceUserModel.EmployeeNo;
                worker.PinCode = deviceUserModel.PinCode;
                worker.Email = sdkEmail;
                // Read before it is overwritten: decides whether an adopted login user's phone follows.
                var previousWorkerPhone = worker.PhoneNumber;
                worker.PhoneNumber = deviceUserModel.PhoneNumber;
                await worker.Update(sdkDbContext).ConfigureAwait(false);

                // The site and the worker's email are saved, so a concurrent create now fails the checks above.
                CreateDeviceUserLock.Release();
                holdsCreateLock = false;

                // Persist Tags as SiteTag entries so tag-based filtering works
                if (deviceUserModel.Tags != null && deviceUserModel.Tags.Any())
                {
                    foreach (var tagId in deviceUserModel.Tags)
                    {
                        var siteTag = new SiteTag
                        {
                            TagId = tagId,
                            SiteId = site.Id
                        };
                        await siteTag.Create(sdkDbContext).ConfigureAwait(false);
                    }
                    Console.WriteLine($"[CreateDeviceUser] Saved {deviceUserModel.Tags.Count} site tags for site {site.Id}");

                    // Reconcile already-deployed future occurrences of any event referencing these worker tags
                    if (reconciliationService != null && deviceUserModel.Tags is { Count: > 0 })
                    {
                        await reconciliationService.ReconcileEventsForWorkerTagsAsync(deviceUserModel.Tags);
                    }
                }

                // Link the same account the checks above accepted - one
                // CreateDeviceUser may link to, with no collision - not a fresh
                // GetByUsernameAsync lookup (whose email fallback renames and saves
                // what it finds), so the linked account is always the one those
                // checks ran against.
                var user = existingAccountForEmail;
                Console.WriteLine($"[CreateDeviceUser] email={deviceUserModel.WorkerEmail} TimeRegEnabled={deviceUserModel.TimeRegistrationEnabled} MobileAccess={deviceUserModel.EnableMobileAccess} userExists={user != null}");
                // CleanupOrphanSiteAsync leaves a FULLY-FORMED site/worker (an active
                // SiteWorker link) alone by design, so it can tell a genuinely successful
                // create apart from a mid-create failure - core.SiteCreate above has
                // already created that link by the time the refusal below can be reached.
                // Removing it first is what makes this site/worker recognised as an
                // orphan, so the shared cleanup actually removes them instead of a no-op.
                // An account CreateDeviceUser may not link to, and any non-race
                // collision, are both refused further up, before core.SiteCreate ever
                // runs, so by the time this UpdateAsync can fail it is either a genuine
                // race (another request created or renamed a colliding account after
                // this call's own pre-check passed) or a refusal that is not about the
                // address at all. The failing result decides the key, so a
                // non-validation failure (e.g. ConcurrencyFailure) is reported as
                // DeviceUserCouldNotBeCreated, not as a collision.
                async Task<OperationDataResult<int>> RefuseAdoptionAndCleanUpAsync(IdentityResult failedUpdate)
                {
                    var siteWorkerLink = await sdkDbContext.SiteWorkers
                        .FirstOrDefaultAsync(sw => sw.SiteId == site.Id && sw.WorkerId == worker.Id
                            && sw.WorkflowState != Constants.WorkflowStates.Removed)
                        .ConfigureAwait(false);
                    if (siteWorkerLink != null)
                    {
                        await siteWorkerLink.Delete(sdkDbContext).ConfigureAwait(false);
                    }
                    await CleanupOrphanSiteAsync().ConfigureAwait(false);
                    return new OperationDataResult<int>(false, EmailRefusalErrorKey(failedUpdate,
                        DeviceUserCouldNotBeCreatedKey, phoneOnly: phoneLogin != null));
                }

                if (user != null)
                {
                    user.FirstName = deviceUserModel.UserFirstName;
                    user.LastName = deviceUserModel.UserLastName;
                    var userPhone = UserPhoneToWrite(previousWorkerPhone, deviceUserModel.PhoneNumber,
                        user.PhoneNumber);
                    if (userPhone != null)
                    {
                        user.PhoneNumber = userPhone;
                    }
                    // After the phone: an adopted phone-only login's number is its user name.
                    ApplyLoginShape(user, deviceUserModel.WorkerEmail, phoneLogin);
                    user.Locale = deviceUserModel.LanguageCode;
                    var result = await userManager.UpdateAsync(user);
                    if (!result.Succeeded)
                    {
                        // Same shape as UpdateDeviceUser's check-and-Reload guard: UpdateAsync
                        // validates before it saves, but the assignments above already
                        // happened on the TRACKED entity, so EF's change tracker keeps them
                        // pending regardless. Reload discards them. Unlike UpdateDeviceUser,
                        // this worker/site were created FOR this call, so there is nothing to
                        // preserve by continuing - fail the whole create and clean up, rather
                        // than leaving an adopted-but-not-actually-linked account behind.
                        Console.WriteLine(
                            $"[CreateDeviceUser] UpdateAsync failed adopting {deviceUserModel.WorkerEmail}: {string.Join(",", result.Errors.Select(e => e.Description))}");
                        await baseDbContext.Entry(user).ReloadAsync().ConfigureAwait(false);
                        return await RefuseAdoptionAndCleanUpAsync(result).ConfigureAwait(false);
                    }
                }
                else
                {
                    // Any worker carrying an email gets a login, so an admin can set a
                    // password for them from property-workers. Synthetic
                    // user_{id}_{site}@microting.invalid addresses count: the address is
                    // a credential, not a mailbox. A phone-only worker gets the phone-only shape.
                    if (hasWorkerEmail || phoneLogin != null)
                    {
                        user = new EformUser
                        {
                            FirstName = deviceUserModel.UserFirstName.Trim(),
                            LastName = deviceUserModel.UserLastName.Trim(),
                            PhoneNumber = NormalizedUserPhone(deviceUserModel.PhoneNumber),
                            Locale = deviceUserModel.LanguageCode,
                            EmailConfirmed = true,
                            TwoFactorEnabled = false,
                            IsGoogleAuthenticatorEnabled = false,
                            TimeZone = "Europe/Copenhagen",
                            Formats = "de-DE"
                        };
                        ApplyLoginShape(user, deviceUserModel.WorkerEmail, phoneLogin);

                        // No password on purpose - same reasoning as the matching comment
                        // in UpdateDeviceUser.
                        var result = await userManager.CreateAsync(user).ConfigureAwait(false);
                        Console.WriteLine($"[CreateDeviceUser] CreateAsync result={result.Succeeded} errors={string.Join(",", result.Errors.Select(e => e.Description))}");
                        if (result.Succeeded)
                        {
                            await userManager.AddToRoleAsync(user, EformRole.User);
                        }
                        else
                        {
                            // Identity validates BEFORE it hits the store, so a rejected
                            // create leaves `user` non-null with Id still 0. Left set, the
                            // unconditional EnsureFallbackSecurityGroupAsync below would
                            // insert a SecurityGroupUser with EformUserId 0, whose FK to
                            // EformUser throws, and that exception reaches the outer catch,
                            // which runs CleanupOrphanSiteAsync and deletes the Site and
                            // Worker just created. Dropping the reference means "no login,
                            // worker still saved" for the inputs Identity refuses: a non-ASCII
                            // local part (the default AllowedUserNameCharacters is untouched
                            // by this app) and a duplicate address under RequireUniqueEmail.
                            user = null;
                        }
                    }
                }

                if (user != null)
                {
                    var securityGroupUserWebAccess = await baseDbContext.SecurityGroupUsers
                        .Include(x => x.SecurityGroup)
                        .Where(x => x.EformUserId == user!.Id)
                        .Where(x => x.SecurityGroup.Name == "eForm users")
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .FirstOrDefaultAsync().ConfigureAwait(false);
                    if (deviceUserModel.WebAccessEnabled == false && securityGroupUserWebAccess != null)
                    {
                        var forDelete =
                            await baseDbContext.SecurityGroupUsers.FirstAsync(x =>
                                x.Id == securityGroupUserWebAccess.Id);
                        baseDbContext.SecurityGroupUsers.RemoveRange(forDelete);
                        await baseDbContext.SaveChangesAsync().ConfigureAwait(false);

                    }

                    if (deviceUserModel.WebAccessEnabled && securityGroupUserWebAccess == null)
                    {
                        var newSecurityGroupUser = new SecurityGroupUser
                        {
                            EformUserId = user!.Id,
                            SecurityGroupId = await GetOrCreateSecurityGroupId(baseDbContext, "eForm users")
                        };
                        baseDbContext.SecurityGroupUsers.Add(newSecurityGroupUser);
                        await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
                    }

                    var securityGroupUserArchive = await baseDbContext.SecurityGroupUsers
                        .Include(x => x.SecurityGroup)
                        .Where(x => x.EformUserId == user!.Id)
                        .Where(x => x.SecurityGroup.Name == "Kun arkiv")
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .FirstOrDefaultAsync().ConfigureAwait(false);
                    if (deviceUserModel.ArchiveEnabled == false && securityGroupUserArchive != null)
                    {
                        var forDelete =
                            await baseDbContext.SecurityGroupUsers.FirstAsync(x => x.Id == securityGroupUserArchive.Id);
                        baseDbContext.SecurityGroupUsers.RemoveRange(forDelete);
                        await baseDbContext.SaveChangesAsync().ConfigureAwait(false);

                    }

                    if (deviceUserModel.ArchiveEnabled && securityGroupUserArchive == null)
                    {
                        var newSecurityGroupUser = new SecurityGroupUser
                        {
                            EformUserId = user!.Id,
                            SecurityGroupId = await GetOrCreateSecurityGroupId(baseDbContext, "Kun arkiv")
                        };
                        baseDbContext.SecurityGroupUsers.Add(newSecurityGroupUser);
                        await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
                    }
                }

                // The Leder flag on the new site (D-L15); the context is non-null whenever lederCaller is (checked at the top).
                await ApplyLederChangeAsync(backendConfigurationPnDbContext!, lederCaller, lederChange, site.Id, logger)
                    .ConfigureAwait(false);

                if (deviceUserModel.TimeRegistrationEnabled == true)
                {
                    try
                    {
                        var callerIsAdmin = await IsAdminAsync(baseDbContext, userId).ConfigureAwait(false);
                        var assignmentSite = new AssignedSite
                        {
                            SiteId = (int)site.MicrotingUid!,
                            CreatedByUserId = userId,
                            UpdatedByUserId = userId,
                            StartMonday = deviceUserModel.StartMonday,
                            EndMonday = deviceUserModel.EndMonday,
                            BreakMonday = deviceUserModel.BreakMonday,
                            StartTuesday = deviceUserModel.StartTuesday,
                            EndTuesday = deviceUserModel.EndTuesday,
                            BreakTuesday = deviceUserModel.BreakTuesday,
                            StartWednesday = deviceUserModel.StartWednesday,
                            EndWednesday = deviceUserModel.EndWednesday,
                            BreakWednesday = deviceUserModel.BreakWednesday,
                            StartThursday = deviceUserModel.StartThursday,
                            EndThursday = deviceUserModel.EndThursday,
                            BreakThursday = deviceUserModel.BreakThursday,
                            StartFriday = deviceUserModel.StartFriday,
                            EndFriday = deviceUserModel.EndFriday,
                            BreakFriday = deviceUserModel.BreakFriday,
                            StartSaturday = deviceUserModel.StartSaturday,
                            EndSaturday = deviceUserModel.EndSaturday,
                            BreakSaturday = deviceUserModel.BreakSaturday,
                            StartSunday = deviceUserModel.StartSunday,
                            EndSunday = deviceUserModel.EndSunday,
                            BreakSunday = deviceUserModel.BreakSunday,
                            EnableMobileAccess = deviceUserModel.EnableMobileAccess,
                            // Time registration specific settings
                            UseGoogleSheetAsDefault = deviceUserModel.UseGoogleSheetAsDefault ?? false,
                            UseOnlyPlanHours = deviceUserModel.UseOnlyPlanHours ?? false,
                            AutoBreakCalculationActive = deviceUserModel.AutoBreakCalculationActive ?? false,
                            AllowPersonalTimeRegistration = deviceUserModel.AllowPersonalTimeRegistration ?? false,
                            AllowEditOfRegistrations = deviceUserModel.AllowEditOfRegistrations ?? false,
                            UsePunchClock = deviceUserModel.UsePunchClock ?? false,
                            UsePunchClockWithAllowRegisteringInHistory = deviceUserModel.UsePunchClockWithAllowRegisteringInHistory ?? false,
                            OverMidnight = deviceUserModel.OverMidnight ?? false,
                            AllowAcceptOfPlannedHours = deviceUserModel.AllowAcceptOfPlannedHours ?? false,
                            DaysBackInTimeAllowedEditingEnabled = deviceUserModel.DaysBackInTimeAllowedEditingEnabled ?? false,
                            DaysBackInTimeAllowedEditing = deviceUserModel.DaysBackInTimeAllowedEditing ?? 2,
                            ThirdShiftActive = deviceUserModel.ThirdShiftActive ?? false,
                            FourthShiftActive = deviceUserModel.FourthShiftActive ?? false,
                            FifthShiftActive = deviceUserModel.FifthShiftActive ?? false,
                            // Manager settings are only set by administrators.
                            IsManager = callerIsAdmin && (deviceUserModel.IsManager ?? false),
                            // Hardcoded: one-minute intervals are the standard for every new time registration
                            // setup and the client's value is ignored (see DeviceUserModel.UseOneMinuteIntervals).
                            // UseOneMinuteIntervalsFrom is left NULL on purpose: OneMinuteModeTimeline then derives
                            // one-minute mode for the site's whole history, whereas stamping today would push
                            // back-dated rows into 5-minute mode.
                            UseOneMinuteIntervals = true,
                            PayRuleSetId = deviceUserModel.PayRuleSetId,
                            // ManagingTagIds = deviceUserModel.ManagingTagIds ?? [] // TODO: Handle ManagingTagIds separately
                        };
                        Console.WriteLine($"[CreateDeviceUser] Creating AssignedSite for siteId={site.MicrotingUid} user={user?.Id}");
                        await assignmentSite.Create(timePlanningDbContext).ConfigureAwait(false);
                        Console.WriteLine($"[CreateDeviceUser] AssignedSite created, id={assignmentSite.Id}");

                        // Without this the worker has time registration but no columns in the
                        // Google Sheet, and the import matches columns by name, so nothing is
                        // ever imported for them -- UpdateDeviceUser has always pushed here.
                        // Guarded because the push reaches a third-party API and reads a plugin
                        // setting that a tenant may not have: neither may cost us the worker.
                        try
                        {
                            await GoogleSheetHelper.PushToGoogleSheet(core, timePlanningDbContext, logger)
                                .ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            logger.LogError(e,
                                "[CreateDeviceUser] Could not push the Google Sheet headers for siteId={SiteId}; the worker was created without sheet columns",
                                site.MicrotingUid);
                            SentrySdk.CaptureException(e);
                        }

                        // Save managing tags for manager
                        if (callerIsAdmin && deviceUserModel.ManagingTagIds != null && deviceUserModel.ManagingTagIds.Any())
                        {
                            foreach (var tagId in deviceUserModel.ManagingTagIds)
                            {
                                var managingTag = new AssignedSiteManagingTag
                                {
                                    AssignedSiteId = assignmentSite.Id,
                                    TagId = tagId
                                };
                                await managingTag.Create(timePlanningDbContext).ConfigureAwait(false);
                            }
                            Console.WriteLine($"[CreateDeviceUser] Saved {deviceUserModel.ManagingTagIds.Count} managing tags for AssignedSite {assignmentSite.Id}");
                        }

                        // "Kun tid" is looked up/created unconditionally so the group is
                        // still seeded even for a no-email time-registration worker; only
                        // the membership row below requires an actual EformUser to attach to.
                        var secGroupId = await GetOrCreateSecurityGroupId(baseDbContext, "Kun tid",
                            timePlanningDbContext);
                        Console.WriteLine($"[CreateDeviceUser] SecurityGroupId for 'Kun tid'={secGroupId}, userId={user?.Id}");
                        // Guard verbatim from UpdateDeviceUser: a worker can have
                        // TimeRegistrationEnabled == true with no WorkerEmail, in which case
                        // no EformUser was created above and user is null here.
                        if (user != null && user.Id != 1)
                        {
                            var newSecurityGroupUser = new SecurityGroupUser
                            {
                                EformUserId = user!.Id,
                                SecurityGroupId = secGroupId
                            };
                            baseDbContext.SecurityGroupUsers.Add(newSecurityGroupUser);
                            await baseDbContext.SaveChangesAsync().ConfigureAwait(false);
                            Console.WriteLine($"[CreateDeviceUser] SecurityGroupUser saved, id={newSecurityGroupUser.Id}");
                        }

                        // Runs after every flag-driven group sync above, so it sees the
                        // final membership set and can apply "none unless another group".
                        if (user != null)
                        {
                            await EnsureFallbackSecurityGroupAsync(baseDbContext, user.Id).ConfigureAwait(false);
                        }

                        return new OperationDataResult<int>(true, site.Id);
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"[CreateDeviceUser] EXCEPTION: {e}");
                        // _logger.LogError(e.Message);
                        return new OperationDataResult<int>(false, DeviceUserCouldNotBeCreatedKey);
                    }
                }

                // Runs after every flag-driven group sync above, so it sees the
                // final membership set and can apply "none unless another group".
                if (user != null)
                {
                    await EnsureFallbackSecurityGroupAsync(baseDbContext, user.Id).ConfigureAwait(false);
                }

                return new OperationDataResult<int>(true, site.Id);
            } catch (Exception ex)
            {
                SentrySdk.CaptureException(ex);
                Console.WriteLine(ex.Message);
                await CleanupOrphanSiteAsync().ConfigureAwait(false);
                return new OperationDataResult<int>(false, DeviceUserCouldNotBeCreatedKey);
            }
            finally
            {
                if (holdsCreateLock)
                {
                    CreateDeviceUserLock.Release();
                }
            }
        }


        public const string WorkerStillAssignedToEventsCannotDeleteKey = "WorkerStillAssignedToEventsCannotDelete";
        public const string WorkerStillAssignedToEventsCannotUnassignPropertyKey = "WorkerStillAssignedToEventsCannotUnassignProperty";

        /// <summary>
        /// The "still assigned to an active event" rule shared by resign, worker delete and
        /// property unassign: live, active (<c>Status</c>) rules that name the site through a
        /// live <c>PlanningSite</c>, or carry one of <paramref name="workerTagIds"/> as a live
        /// worker tag. Inactive legacy rows never block, as before.
        /// </summary>
        public static IQueryable<AreaRulePlanning> ActiveEventsAssignedTo(
            BackendConfigurationPnDbContext backendConfigurationPnDbContext, int siteId, List<int> workerTagIds)
            => backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed && x.Status)
                .Where(x =>
                    x.PlanningSites.Any(y => y.WorkflowState != Constants.WorkflowStates.Removed
                                             && y.SiteId == siteId)
                    || x.AreaRulePlanningWorkerTags.Any(wt => wt.WorkflowState != Constants.WorkflowStates.Removed
                                                              && workerTagIds.Contains(wt.TagId)));

        public static async Task DeleteAllEntriesForPropertyAssignment(PropertyWorker propertyAssignment, Core core,
            Property property, MicrotingDbContext sdkDbContext,
            CaseTemplatePnDbContext caseTemplatePnDbContext,
            BackendConfigurationPnDbContext backendConfigurationPnDbContext, ItemsPlanningPnDbContext itemsPlanningPnDbContext)
        {
            var documentSites = await caseTemplatePnDbContext.DocumentSites.Where(x => x.SdkSiteId == propertyAssignment.WorkerId).ToListAsync();

            // Delete all entries from DocumentSites
            foreach (var documentSite in documentSites)
            {
                if (documentSite.SdkCaseId != 0)
                {
                    await core.CaseDelete(documentSite.SdkCaseId);
                }
                await documentSite.Delete(caseTemplatePnDbContext).ConfigureAwait(false);
            }

            var planningSites = await backendConfigurationPnDbContext.PlanningSites
                .Join(backendConfigurationPnDbContext.AreaRulePlannings,
                    ps => ps.AreaRulePlanningsId,
                    arp => arp.Id,
                    (ps, arp) => new
                    {
                        ps.Id,
                        ps.SiteId,
                        arp.PropertyId,
                        ps.WorkflowState,
                        arp.ItemPlanningId,
                        ArpId = arp.Id
                    })
                .Where(x => x.SiteId == propertyAssignment.WorkerId)
                .Where(x => x.PropertyId == propertyAssignment.PropertyId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync().ConfigureAwait(false);

            foreach (var planningSite in planningSites)
            {
                // A legacy row with ItemPlanningId 0 has no items-planning side at all:
                // only its BC assignment is removed. Looking up Planning 0 used to throw
                // here and stop the cleanup halfway, leaving the remaining assignments
                // of the worker behind (#1376).
                if (planningSite.ItemPlanningId == 0)
                {
                    var legacyPlanningSite = await backendConfigurationPnDbContext.PlanningSites
                        .FirstAsync(x => x.Id == planningSite.Id).ConfigureAwait(false);
                    await legacyPlanningSite.Delete(backendConfigurationPnDbContext).ConfigureAwait(false);
                    continue;
                }

                // Every live row, not SingleOrDefault: plannings created before #1385 carry
                // two rows per site, which made SingleOrDefault throw and left one behind.
                var itemPlanningSites = await itemsPlanningPnDbContext.PlanningSites
                    .Where(x => x.SiteId == propertyAssignment.WorkerId
                                && x.PlanningId == planningSite.ItemPlanningId
                                && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync().ConfigureAwait(false);

                foreach (var itemPlanningSite in itemPlanningSites)
                {
                    await itemPlanningSite.Delete(itemsPlanningPnDbContext).ConfigureAwait(false);
                }

                var itemPlanningCaseSites = await itemsPlanningPnDbContext.PlanningCaseSites
                    .Where(x => x.PlanningId == planningSite.ItemPlanningId
                                && x.MicrotingSdkSiteId == propertyAssignment.WorkerId
                                && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync().ConfigureAwait(false);

                foreach (var planningCaseSite in itemPlanningCaseSites)
                {
                    var result =
                        await sdkDbContext.Cases.SingleOrDefaultAsync(x => x.Id == planningCaseSite.MicrotingSdkCaseId).ConfigureAwait(false);
                    if (result is {MicrotingUid: { }})
                    {
                        await core.CaseDelete((int)result.MicrotingUid).ConfigureAwait(false);
                    }
                    else
                    {
                        var clSites = await sdkDbContext.CheckListSites.SingleAsync(x =>
                            x.Id == planningCaseSite.MicrotingCheckListSitId).ConfigureAwait(false);

                        await core.CaseDelete(clSites.MicrotingUid).ConfigureAwait(false);
                    }
                }

                var dbPlanningSite = await backendConfigurationPnDbContext.PlanningSites
                    .FirstAsync(x => x.Id == planningSite.Id).ConfigureAwait(false);

                await dbPlanningSite.Delete(backendConfigurationPnDbContext).ConfigureAwait(false);

                itemPlanningCaseSites = await itemsPlanningPnDbContext.PlanningCaseSites
                    .Where(x => x.PlanningId == planningSite.ItemPlanningId
                                && x.MicrotingSdkSiteId != propertyAssignment.WorkerId
                                && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync().ConfigureAwait(false);

                if (itemPlanningCaseSites.Count == 0)
                {
                    var itemPlanning = await itemsPlanningPnDbContext.Plannings
                        .FirstOrDefaultAsync(x => x.Id == planningSite.ItemPlanningId).ConfigureAwait(false);
                    if (itemPlanning == null)
                    {
                        // The rule points at a planning that no longer exists: nothing
                        // to remove on the items-planning side.
                        continue;
                    }

                    await itemPlanning.Delete(itemsPlanningPnDbContext).ConfigureAwait(false);
                    var compliance = await backendConfigurationPnDbContext.Compliances.SingleOrDefaultAsync(x => x.PlanningId == itemPlanning.Id).ConfigureAwait(false);
                    if (compliance != null)
                    {
                        await compliance.Delete(backendConfigurationPnDbContext).ConfigureAwait(false);
                    }
                    // var property = await _backendConfigurationPnDbContext.Properties.SingleAsync(x => x.Id == compliance.PropertyId);
                    if (HiddenOverdueRule.ExcludeNeverOverdue(backendConfigurationPnDbContext.Compliances, backendConfigurationPnDbContext, DateTime.UtcNow).Any(x => x.PropertyId == property.Id && x.Deadline < DateTime.UtcNow && x.WorkflowState != Constants.WorkflowStates.Removed))
                    {
                        property.ComplianceStatusThirty = 2;
                        property.ComplianceStatus = 2;
                    }
                    else
                    {
                        if (!backendConfigurationPnDbContext.Compliances.Any(x =>
                                x.PropertyId == property.Id && x.WorkflowState != Constants.WorkflowStates.Removed))
                        {
                            property.ComplianceStatusThirty = 0;
                            property.ComplianceStatus = 0;
                        }
                    }

                    await property.Update(backendConfigurationPnDbContext).ConfigureAwait(false);

                    var areaRulePlanning = await backendConfigurationPnDbContext.AreaRulePlannings
                        .Where(x => x.Id == planningSite.ArpId)
                        .FirstAsync().ConfigureAwait(false);
                    areaRulePlanning.Status = false;
                    await areaRulePlanning.Update(backendConfigurationPnDbContext).ConfigureAwait(false);
                }
            }
        }

        public static async Task<OperationResult> UpdateSimplifiedDeviceUser(SimpleDeviceUserModel deviceUserModel, Core core, int userServiceUserId, BackendConfigurationPnDbContext backendConfigurationPnDbContext, TimePlanningPnDbContext timePlanningDbContext)
        {
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var site = await sdkDbContext.Sites.FirstAsync(x => x.MicrotingUid == deviceUserModel.SiteMicrotingUid).ConfigureAwait(false);

            var propertyWorkers = await backendConfigurationPnDbContext.PropertyWorkers
                .Where(x => x.WorkerId == site.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync().ConfigureAwait(false);

            foreach (var propertyWorker in propertyWorkers)
            {
                propertyWorker.PinCode = deviceUserModel.PinCode;
                propertyWorker.EmployeeNo = deviceUserModel.EmployeeNo;
                // TODO add employee number
                await propertyWorker.Update(backendConfigurationPnDbContext).ConfigureAwait(false);
            }

            return new OperationResult(true, "DeviceUserUpdatedSuccessfully");
        }
}