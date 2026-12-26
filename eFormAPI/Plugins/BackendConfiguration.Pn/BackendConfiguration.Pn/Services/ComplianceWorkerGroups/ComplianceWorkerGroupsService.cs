#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkerGroups;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using ComplianceTemplates;
using InboundMail;
using Infrastructure.Helpers;
using Infrastructure.Models;
using Infrastructure.Models.AssignmentWorker;
using Infrastructure.Models.ComplianceWorkerGroups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using ControlState = Microting.EformBackendConfigurationBase.Infrastructure.Const.ControlState;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using WorkerTagMembership;
using Tag = Microting.eForm.Infrastructure.Data.Entities.Tag;

/// <summary>
/// "Compliance (ny)" › "Grupper" (R11, spec 2026-12-26-compliance-grupper-r11-design.md). A group is an SDK tag with a
/// live member or a live <see cref="WorkerGroupSetting"/>; the setting holds its Ansvarsområde and marks Miljøteam.
/// Membership is written only through the shared UpdateDeviceUser (and property access through the shared assignment
/// Update), exactly as the old page and R9's Redigér write it. Turning the module on calls nothing here (M9).
/// </summary>
public sealed class ComplianceWorkerGroupsService(
    BackendConfigurationPnDbContext db,
    IEFormCoreService coreHelper,
    IWorkerTagMembershipService membership,
    IBackendConfigurationAssignmentWorkerService workers,
    IUserService userService,
    ILogger<ComplianceWorkerGroupsService> logger)
{
    /// <summary>Every write that can create or rename a tag holds this MySQL named lock (per tenant database).</summary>
    internal const string LockName = "compliance-worker-groups";

    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;

    public async Task<WorkerGroupListModel> ListAsync(CancellationToken ct = default)
    {
        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var settings = await LiveSettingsAsync(ct).ConfigureAwait(false);
        var tags = await GroupTagsAsync(sdk, settings.Keys, ct).ConfigureAwait(false);
        var tagIds = tags.Select(x => x.Id).ToList();
        var membersByTag = await membership.GetLiveMemberSiteIdsByTagAsync(tagIds, ct).ConfigureAwait(false);
        var openTasks = await OpenTasksAsync(tagIds, ct).ConfigureAwait(false);
        var people = await PeopleAsync(sdk, membersByTag.Values.SelectMany(x => x)
            .Concat(openTasks.SelectMany(x => x.Members)).Distinct().ToList(), ct).ConfigureAwait(false);

        var rows = tags.Select(tag =>
        {
            var setting = settings.GetValueOrDefault(tag.Id);
            var isMiljoeteam = setting?.Kind == WorkerGroupKind.Miljoeteam;
            return new WorkerGroupRow
            {
                TagId = tag.Id,
                Name = tag.Name,
                Description = setting?.Description,
                Kind = isMiljoeteam ? WorkerGroupKinds.Miljoeteam : WorkerGroupKinds.Normal,
                Locked = isMiljoeteam,
                Members = Members(membersByTag.GetValueOrDefault(tag.Id) ?? [], people),
                OpenTasks = openTasks.Where(x => x.TagId == tag.Id)
                    .Select(x => new WorkerGroupOpenTasks
                    {
                        PropertyId = x.PropertyId, PropertyName = x.PropertyName, Count = x.Count,
                        Members = Members(x.Members, people)
                    })
                    .OrderBy(x => x.PropertyName, StringComparer.CurrentCultureIgnoreCase).ToList()
            };
        });
        return new WorkerGroupListModel
        {
            Groups = rows.OrderByDescending(x => x.Locked).ThenBy(x => x.Name, TagNameComparer.Danish)
                .ThenBy(x => x.TagId).ToList()
        };
    }

    /// <summary>"Ny gruppe".</summary>
    public Task<WorkerGroupCreatedModel> CreateAsync(WorkerGroupSaveModel model, CancellationToken ct = default) =>
        LockedAsync(async () =>
        {
            var name = ValidName(model.Name);
            var description = WorkerGroupNames.Description(model.Description);
            await using var sdk = await SdkAsync().ConfigureAwait(false);
            await RefuseTakenNameAsync(sdk, name, exceptTagId: null, ct).ConfigureAwait(false);
            var tagId = await CreateGroupAsync(sdk, name, description, WorkerGroupKind.Normal).ConfigureAwait(false);
            return new WorkerGroupCreatedModel { TagId = tagId };
        });

    /// <summary>Redigér: Navn and Ansvarsområde. Miljøteam keeps its name (only its Ansvarsområde is saved).</summary>
    public Task<bool> UpdateAsync(int tagId, WorkerGroupSaveModel model, CancellationToken ct = default) =>
        LockedAsync(async () =>
        {
            var name = ValidName(model.Name);
            var description = WorkerGroupNames.Description(model.Description);
            await using var sdk = await SdkAsync().ConfigureAwait(false);
            var tag = await GroupTagAsync(sdk, tagId, ct).ConfigureAwait(false);
            var setting = await db.WorkerGroupSettings.SingleOrDefaultAsync(x => x.TagId == tagId, ct)
                .ConfigureAwait(false);
            var isMiljoeteam = setting is { WorkflowState: not Removed, Kind: WorkerGroupKind.Miljoeteam };
            if (name != tag.Name)
            {
                if (isMiljoeteam)
                {
                    throw ComplianceRequestException.Conflict(ComplianceWorkerGroupErrors.Locked);
                }

                await RefuseTakenNameAsync(sdk, name, tagId, ct).ConfigureAwait(false);
                tag.Name = name;
                await tag.Update(sdk).ConfigureAwait(false);
            }

            if (setting == null)
            {
                if (description != null)
                {
                    await NewSetting(tagId, description, WorkerGroupKind.Normal).Create(db).ConfigureAwait(false);
                }
            }
            else if (setting.Description != description || setting.WorkflowState == Removed)
            {
                if (setting.WorkflowState == Removed)
                {
                    // A removed setting is never the live Miljøteam (that one is live): it comes back as a normal group.
                    setting.Kind = WorkerGroupKind.Normal;
                }

                setting.Description = description;
                setting.WorkflowState = Created;
                setting.UpdatedByUserId = userService.UserId;
                await setting.Update(db).ConfigureAwait(false);
            }

            return true;
        });

    /// <summary>Slet: only an empty group that no live control, rollout or calendar task uses. Never Miljøteam.</summary>
    public async Task DeleteAsync(int tagId, CancellationToken ct = default)
    {
        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var tag = await GroupTagAsync(sdk, tagId, ct).ConfigureAwait(false);
        var setting = await db.WorkerGroupSettings
            .SingleOrDefaultAsync(x => x.TagId == tagId && x.WorkflowState != Removed, ct).ConfigureAwait(false);
        if (setting?.Kind == WorkerGroupKind.Miljoeteam)
        {
            throw ComplianceRequestException.Conflict(ComplianceWorkerGroupErrors.Locked);
        }

        if ((await membership.GetLiveMemberSiteIdsAsync([tagId], ct).ConfigureAwait(false)).Count > 0)
        {
            throw ComplianceRequestException.Conflict(ComplianceWorkerGroupErrors.NotEmpty);
        }

        if (await IsInUseAsync(tagId, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(ComplianceWorkerGroupErrors.InUse);
        }

        await tag.Delete(sdk).ConfigureAwait(false);
        if (setting != null)
        {
            setting.UpdatedByUserId = userService.UserId;
            await setting.Delete(db).ConfigureAwait(false);
        }
    }

    /// <summary>Tilføj (<paramref name="member"/> true) or Fjern, through the shared save. Not on Miljøteam.</summary>
    public async Task SetMemberAsync(int tagId, int siteId, bool member, CancellationToken ct = default)
    {
        await using (var sdk = await SdkAsync().ConfigureAwait(false))
        {
            await GroupTagAsync(sdk, tagId, ct).ConfigureAwait(false);
        }

        if (await db.WorkerGroupSettings.AnyAsync(x => x.TagId == tagId && x.WorkflowState != Removed
                                                         && x.Kind == WorkerGroupKind.Miljoeteam, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(ComplianceWorkerGroupErrors.Locked);
        }

        var current = await ActiveWorkerAsync(siteId).ConfigureAwait(false);
        if (current.Tags.Contains(tagId) == member)
        {
            return;
        }

        current.Tags = member ? [..current.Tags, tagId] : current.Tags.Where(x => x != tagId).ToList();
        await Shared(workers.UpdateDeviceUser(current)).ConfigureAwait(false);
    }

    public async Task<StandardGroupsPreviewModel> StandardPreviewAsync(CancellationToken ct = default)
    {
        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var names = await GroupTagsAsync(sdk, null, ct).ConfigureAwait(false);
        var state = (await MiljoeteamStateAsync(sdk, ct).ConfigureAwait(false)).State;
        return new StandardGroupsPreviewModel
        {
            Names = WorkerGroupNames.Preview(names.Select(x => x.Name))
                .Select(x => new StandardGroupPreviewRow { Name = x.Name, Exists = x.Exists }).ToList(),
            MiljoeteamMissing = state == MiljoeteamStates.Missing
        };
    }

    /// <summary>"Opret standardgrupper": the chosen standard names that do not exist by now, then Miljøteam. Add-only.</summary>
    public Task<StandardGroupsResultModel> CreateStandardAsync(StandardGroupsCreateModel model,
        CancellationToken ct = default) =>
        LockedAsync(async () =>
        {
            var chosen = (model.Names ?? []).Select(WorkerGroupNames.Normalize).ToList();
            await using var sdk = await SdkAsync().ConfigureAwait(false);
            var result = new StandardGroupsResultModel();
            var existing = (await GroupTagsAsync(sdk, null, ct).ConfigureAwait(false)).Select(x => x.Name).ToList();
            foreach (var (name, exists) in WorkerGroupNames.Preview(existing))
            {
                if (!chosen.Any(x => WorkerGroupNames.Same(x, name)))
                {
                    continue;
                }

                if (exists)
                {
                    result.Skipped.Add(name);
                    continue;
                }

                await CreateGroupAsync(sdk, name, null, WorkerGroupKind.Normal).ConfigureAwait(false);
                result.Created.Add(name);
            }

            await EnsureLockedAsync(sdk, repair: false, ct).ConfigureAwait(false);
            return result;
        });

    /// <summary>
    /// Miljøteam on first use (M9): missing → adopt a live "Miljøteam" tag by name once, else create it. Deleted outside
    /// the plugin → nothing, unless <paramref name="repair"/> ("Opret Miljøteam igen"). Answers the state and, when ok,
    /// the live properties without an active Miljøteam member.
    /// </summary>
    public async Task<MiljoeteamStatusModel> EnsureMiljoeteamAsync(bool repair, CancellationToken ct = default)
    {
        await using (var sdk = await SdkAsync().ConfigureAwait(false))
        {
            var state = await MiljoeteamStateAsync(sdk, ct).ConfigureAwait(false);
            if (!NeedsWrite(state, repair))
            {
                return await StatusAsync(sdk, state, ct).ConfigureAwait(false);
            }
        }

        return await LockedAsync(async () =>
        {
            await using var sdk = await SdkAsync().ConfigureAwait(false);
            var state = await EnsureLockedAsync(sdk, repair, ct).ConfigureAwait(false);
            return await StatusAsync(sdk, state, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>"Tildel Miljøteam på ‹ejendom›": access to the property first (when missing), then Miljøteam.</summary>
    public async Task<MiljoeteamAssignResultModel> AssignMiljoeteamAsync(MiljoeteamAssignModel model,
        CancellationToken ct = default)
    {
        var siteIds = (model.SiteIds ?? []).Distinct().ToList();
        if (siteIds.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(ComplianceWorkerGroupErrors.WorkerRequired);
        }

        if (!await db.Properties.AnyAsync(x => x.Id == model.PropertyId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceWorkerGroupErrors.NotFound);
        }

        int tagId;
        await using (var sdk = await SdkAsync().ConfigureAwait(false))
        {
            var state = await MiljoeteamStateAsync(sdk, ct).ConfigureAwait(false);
            tagId = state.State == MiljoeteamStates.Ok
                ? state.TagId!.Value
                : throw ComplianceRequestException.Conflict(ComplianceWorkerGroupErrors.MiljoeteamNotReady);
        }

        var result = new MiljoeteamAssignResultModel();
        foreach (var siteId in siteIds)
        {
            var current = await ActiveWorkerAsync(siteId).ConfigureAwait(false);
            if (!current.PropertyIds.Contains(model.PropertyId))
            {
                await Shared(workers.Update(new PropertyAssignWorkersModel
                {
                    SiteId = siteId,
                    Assignments = current.PropertyIds.Append(model.PropertyId).Distinct()
                        .Select(id => new PropertyAssignmentWorkerModel { PropertyId = id, IsChecked = true }).ToList(),
                    TimeRegistrationEnabled = current.TimeRegistrationEnabled == true,
                    TaskManagementEnabled = current.TaskManagementEnabled == true
                })).ConfigureAwait(false);
                current = await ActiveWorkerAsync(siteId).ConfigureAwait(false);
            }

            if (!current.Tags.Contains(tagId))
            {
                current.Tags = [..current.Tags, tagId];
                await Shared(workers.UpdateDeviceUser(current)).ConfigureAwait(false);
            }

            result.Names.Add($"{current.UserFirstName} {current.UserLastName}".Trim());
        }

        return result;
    }

    private sealed record MiljoeteamState(string State, int? TagId, string? Name);

    /// <summary>Missing, or deleted outside with "Opret Miljøteam igen": the only states that write.</summary>
    private static bool NeedsWrite(MiljoeteamState state, bool repair) =>
        state.State == MiljoeteamStates.Missing || (state.State == MiljoeteamStates.DeletedOutside && repair);

    private sealed record OpenTasksRow(int TagId, int PropertyId, string PropertyName, int Count, HashSet<int> Members);

    private sealed record Person(string Name, string? Initials, string? RoleName);

    private async Task<MiljoeteamState> MiljoeteamStateAsync(MicrotingDbContext sdk, CancellationToken ct)
    {
        var setting = await LiveMiljoeteamSettingAsync(ct).ConfigureAwait(false);
        if (setting == null)
        {
            return new MiljoeteamState(MiljoeteamStates.Missing, null, null);
        }

        var name = await sdk.Tags.AsNoTracking().Where(x => x.Id == setting.TagId && x.WorkflowState == Created)
            .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return name == null
            ? new MiljoeteamState(MiljoeteamStates.DeletedOutside, setting.TagId, null)
            : new MiljoeteamState(MiljoeteamStates.Ok, setting.TagId, name);
    }

    private Task<WorkerGroupSetting?> LiveMiljoeteamSettingAsync(CancellationToken ct) =>
        db.WorkerGroupSettings
            .Where(x => x.WorkflowState != Removed && x.Kind == WorkerGroupKind.Miljoeteam)
            .OrderBy(x => x.Id).FirstOrDefaultAsync(ct)!;

    /// <summary>Holds the lock. Adopts by name (the lowest id) or creates, then points the Miljøteam setting at it.</summary>
    private async Task<MiljoeteamState> EnsureLockedAsync(MicrotingDbContext sdk, bool repair, CancellationToken ct)
    {
        var state = await MiljoeteamStateAsync(sdk, ct).ConfigureAwait(false);
        if (!NeedsWrite(state, repair))
        {
            return state;
        }

        var adopted = (await LiveTagNamesAsync(sdk, ct).ConfigureAwait(false))
            .Where(x => WorkerGroupNames.Same(x.Name, WorkerGroupNames.Miljoeteam)).OrderBy(x => x.Id)
            .Select(x => (int?)x.Id).FirstOrDefault();
        var tagId = adopted ?? await CreateTagAsync(sdk, WorkerGroupNames.Miljoeteam).ConfigureAwait(false);

        var target = await db.WorkerGroupSettings.SingleOrDefaultAsync(x => x.TagId == tagId, ct).ConfigureAwait(false);
        if (target == null)
        {
            target = NewSetting(tagId, null, WorkerGroupKind.Miljoeteam);
            await target.Create(db).ConfigureAwait(false);
        }
        else
        {
            target.Kind = WorkerGroupKind.Miljoeteam;
            target.WorkflowState = Created;
            target.UpdatedByUserId = userService.UserId;
            await target.Update(db).ConfigureAwait(false);
        }

        // Repair: the setting of the deleted tag goes, so the lookup by id finds the new one.
        foreach (var old in await db.WorkerGroupSettings
                     .Where(x => x.WorkflowState != Removed && x.Kind == WorkerGroupKind.Miljoeteam && x.Id != target.Id)
                     .ToListAsync(ct).ConfigureAwait(false))
        {
            old.UpdatedByUserId = userService.UserId;
            await old.Delete(db).ConfigureAwait(false);
        }

        logger.LogInformation("Compliance groups: Miljøteam is tag {TagId} ({How})", tagId,
            adopted != null ? "adopted by name" : "created");
        return await MiljoeteamStateAsync(sdk, ct).ConfigureAwait(false);
    }

    private async Task<MiljoeteamStatusModel> StatusAsync(MicrotingDbContext sdk, MiljoeteamState state,
        CancellationToken ct)
    {
        var properties = await db.Properties.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .Select(x => new MiljoeteamPropertyModel { Id = x.Id, Name = x.Name, City = x.City })
            .ToListAsync(ct).ConfigureAwait(false);
        var status = new MiljoeteamStatusModel
        {
            State = state.State, TagId = state.TagId, Name = state.Name, PropertyCount = properties.Count
        };
        if (state.State != MiljoeteamStates.Ok || properties.Count == 0)
        {
            return status;
        }

        var tagId = state.TagId!.Value;
        var covered = await membership.GetLiveMemberSiteIdsByPropertyAndTagAsync(
            properties.Select(x => (x.Id, tagId)).ToList(), ct).ConfigureAwait(false);
        status.Without = properties.Where(x => covered.GetValueOrDefault((x.Id, tagId)) is not { Count: > 0 })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return status;
    }

    /// <summary>Open Compliance (ny) controls per group and property, with the group's members on that property.</summary>
    private async Task<List<OpenTasksRow>> OpenTasksAsync(List<int> tagIds, CancellationToken ct)
    {
        if (tagIds.Count == 0)
        {
            return [];
        }

        var counts = await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.AreaRulePlanningId > 0 && x.State != ControlState.Closed
                        && tagIds.Contains(x.WrittenWorkerTagId))
            .GroupBy(x => new { x.WrittenWorkerTagId, x.PropertyId })
            .Select(g => new { g.Key.WrittenWorkerTagId, g.Key.PropertyId, Count = g.Count() })
            .ToListAsync(ct).ConfigureAwait(false);
        if (counts.Count == 0)
        {
            return [];
        }

        var propertyIds = counts.Select(x => x.PropertyId).Distinct().ToList();
        var names = await db.Properties.AsNoTracking().Where(x => propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var members = await membership.GetLiveMemberSiteIdsByPropertyAndTagAsync(
            counts.Select(x => (x.PropertyId, x.WrittenWorkerTagId)).ToList(), ct).ConfigureAwait(false);
        return counts.Where(x => names.ContainsKey(x.PropertyId))
            .Select(x => new OpenTasksRow(x.WrittenWorkerTagId, x.PropertyId, names[x.PropertyId], x.Count,
                members.GetValueOrDefault((x.PropertyId, x.WrittenWorkerTagId)) ?? []))
            .ToList();
    }

    /// <summary>A live rollout, open control or live calendar task assigns tasks to the group.</summary>
    private async Task<bool> IsInUseAsync(int tagId, CancellationToken ct) =>
        await db.ControlRollouts.AnyAsync(x => x.WorkflowState != Removed && x.DefaultWorkerTagId == tagId, ct)
            .ConfigureAwait(false)
        || await db.ControlRolloutProperties.AnyAsync(x => x.WorkflowState != Removed && x.WorkerTagId == tagId, ct)
            .ConfigureAwait(false)
        || await db.ControlTaskLinks.AnyAsync(x => x.WorkflowState != Removed && x.State != ControlState.Closed
                                                   && x.WrittenWorkerTagId == tagId, ct).ConfigureAwait(false)
        || await db.AreaRulePlanningWorkerTags.AnyAsync(x => x.WorkflowState != Removed && x.TagId == tagId, ct)
            .ConfigureAwait(false);

    private async Task<Dictionary<int, Person>> PeopleAsync(MicrotingDbContext sdk, List<int> siteIds,
        CancellationToken ct)
    {
        if (siteIds.Count == 0)
        {
            return [];
        }

        var sites = await sdk.Sites.AsNoTracking().Where(x => siteIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? "", ct).ConfigureAwait(false);
        var profiles = await db.WorkerProfiles.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && siteIds.Contains(x.SiteId))
            .Select(x => new { x.SiteId, x.Initials, x.RoleId }).ToListAsync(ct).ConfigureAwait(false);
        var roles = await db.WorkerRoles.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var bySite = profiles.ToDictionary(x => x.SiteId);
        return sites.ToDictionary(x => x.Key, x =>
        {
            var profile = bySite.GetValueOrDefault(x.Key);
            return new Person(x.Value, profile?.Initials,
                profile?.RoleId is { } roleId ? roles.GetValueOrDefault(roleId) : null);
        });
    }

    private static List<WorkerGroupMember> Members(IEnumerable<int> siteIds, Dictionary<int, Person> people) =>
        siteIds.Where(people.ContainsKey)
            .Select(id => new WorkerGroupMember
            {
                SiteId = id, Name = people[id].Name, Initials = people[id].Initials, RoleName = people[id].RoleName
            })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.SiteId).ToList();

    private async Task<Dictionary<int, WorkerGroupSetting>> LiveSettingsAsync(CancellationToken ct) =>
        await db.WorkerGroupSettings.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.TagId, ct).ConfigureAwait(false);

    /// <summary>A live tag that is a group (a live member or a live setting); otherwise not found.</summary>
    private async Task<Tag> GroupTagAsync(MicrotingDbContext sdk, int tagId, CancellationToken ct)
    {
        var tag = await sdk.Tags.SingleOrDefaultAsync(x => x.Id == tagId && x.WorkflowState == Created, ct)
            .ConfigureAwait(false);
        var isGroup = tag != null
                      && (await db.WorkerGroupSettings.AnyAsync(x => x.TagId == tagId && x.WorkflowState != Removed, ct)
                              .ConfigureAwait(false)
                          || (await membership.GetLiveMemberSiteIdsAsync([tagId], ct).ConfigureAwait(false)).Count > 0);
        return isGroup ? tag! : throw ComplianceRequestException.NotFound(ComplianceWorkerGroupErrors.NotFound);
    }

    /// <summary>
    /// The groups: live tags with a live member or a live setting (<paramref name="settingTagIds"/>, read when null).
    /// </summary>
    private async Task<List<(int Id, string Name)>> GroupTagsAsync(MicrotingDbContext sdk,
        IEnumerable<int>? settingTagIds, CancellationToken ct)
    {
        var withSetting = settingTagIds?.ToList() ?? await db.WorkerGroupSettings.AsNoTracking()
            .Where(x => x.WorkflowState != Removed).Select(x => x.TagId).ToListAsync(ct).ConfigureAwait(false);
        var groupIds = (await membership.GetTagIdsWithLiveMembersAsync(ct).ConfigureAwait(false))
            .Concat(withSetting).Distinct().ToList();
        return (await sdk.Tags.AsNoTracking().Where(x => x.WorkflowState == Created && groupIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Name }).ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.Id, x.Name ?? "")).ToList();
    }

    private static async Task<List<(int Id, string Name)>> LiveTagNamesAsync(MicrotingDbContext sdk,
        CancellationToken ct) =>
        (await sdk.Tags.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Name }).ToListAsync(ct).ConfigureAwait(false))
        .Select(x => (x.Id, x.Name ?? "")).ToList();

    /// <summary>Names are unique among groups, ignoring case (ruling R11); a template tag's name does not count.</summary>
    private async Task RefuseTakenNameAsync(MicrotingDbContext sdk, string name, int? exceptTagId,
        CancellationToken ct)
    {
        if ((await GroupTagsAsync(sdk, null, ct).ConfigureAwait(false))
            .Any(x => x.Id != exceptTagId && WorkerGroupNames.Same(x.Name, name)))
        {
            throw ComplianceRequestException.Conflict(ComplianceWorkerGroupErrors.NameInUse);
        }
    }

    private static string ValidName(string? name)
    {
        var errors = WorkerGroupNames.Validate(name);
        return errors.Count > 0 ? throw ComplianceRequestException.BadRequest(errors) : WorkerGroupNames.Normalize(name);
    }

    private async Task<int> CreateGroupAsync(MicrotingDbContext sdk, string name, string? description,
        WorkerGroupKind kind)
    {
        var tagId = await CreateTagAsync(sdk, name).ConfigureAwait(false);
        await NewSetting(tagId, description, kind).Create(db).ConfigureAwait(false);
        return tagId;
    }

    /// <summary>
    /// A new row, never Core.TagCreate: that one revives a removed tag of the same name, with its old id and members.
    /// </summary>
    private static async Task<int> CreateTagAsync(MicrotingDbContext sdk, string name)
    {
        var tag = new Tag { Name = name };
        await tag.Create(sdk).ConfigureAwait(false);
        return tag.Id;
    }

    private WorkerGroupSetting NewSetting(int tagId, string? description, WorkerGroupKind kind) => new()
    {
        TagId = tagId, Description = description, Kind = kind,
        CreatedByUserId = userService.UserId, UpdatedByUserId = userService.UserId
    };

    private async Task<DeviceUserModel> ActiveWorkerAsync(int siteId)
    {
        var result = await workers.IndexDeviceUser(new PropertyWorkersFiltrationModel
        {
            ShowResigned = false, PropertyIds = [], TagIds = [], RefreshAppVersions = false
        }).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        return result.Model.FirstOrDefault(x => x.SiteId == siteId)
               ?? throw ComplianceRequestException.NotFound(ComplianceWorkers.ComplianceWorkerErrors.NotFound);
    }

    /// <summary>
    /// The shared save's refusal is the answer. Its message is already localised, and the localizer hands back a
    /// string that is not a key unchanged.
    /// </summary>
    private static async Task Shared(Task<Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationResult> call)
    {
        var result = await call.ConfigureAwait(false);
        if (!result.Success)
        {
            throw ComplianceRequestException.BadRequest(result.Message);
        }
    }

    private async Task<MicrotingDbContext> SdkAsync() =>
        (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();

    private Task<T> LockedAsync<T>(Func<Task<T>> work) =>
        InboxNamedLock.RunAsync(db, LockName, work,
            () => throw ComplianceRequestException.Conflict(ComplianceWorkerGroupErrors.Busy), logger);
}
