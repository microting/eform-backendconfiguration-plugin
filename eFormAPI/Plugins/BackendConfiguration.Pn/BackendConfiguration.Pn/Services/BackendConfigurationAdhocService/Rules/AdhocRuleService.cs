#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Infrastructure.Helpers;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <inheritdoc />
public sealed class AdhocRuleService(
    BackendConfigurationPnDbContext db,
    IAdhocAccessResolver accessResolver,
    TimeProvider? time = null) : IAdhocRuleService
{
    /// <summary>The install-report window of oldClientInstalls30d (§9.4).</summary>
    private static readonly TimeSpan InstallWindow = TimeSpan.FromDays(30);

    public async Task<AdhocRuleModel> GetSubmitOnlyAsync(AdhocActor actor)
    {
        var access = await accessResolver.ResolveAsync(actor);
        AdhocPolicy.Require(AdhocOperation.ReadRules, access, null);
        return await ReadAsync();
    }

    public async Task<AdhocRuleModel> UpdateSubmitOnlyAsync(AdhocActor actor, AdhocRuleUpdateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var access = await accessResolver.ResolveAsync(actor);
        AdhocPolicy.Require(AdhocOperation.WriteRules, access, null);

        // W33: groups and "everyone" are exclusive; groups given win.
        var groupIds = (model.GroupIds ?? []).Distinct().ToList();
        var appliesToAll = groupIds.Count == 0 && model.AppliesToAll;
        if (model.Enabled && !appliesToAll && groupIds.Count == 0)
        {
            throw new ArgumentException("An enabled rule must apply to everyone or to at least one group.",
                nameof(model));
        }

        await AdhocWrite.InTransactionAsync(db, async () =>
        {
            var rule = await LoadOrCreateRuleAsync();
            rule.Enabled = model.Enabled;
            rule.AppliesToAll = appliesToAll;
            rule.WorkflowState = Constants.WorkflowStates.Created;
            await rule.Update(db);
            await ReconcileGroupsAsync(rule.Id, groupIds);
        });

        db.ChangeTracker.Clear();
        return await ReadAsync();
    }

    /// <summary>
    /// Seeds submit_only (off, for everyone; R-4) when it is missing. A parallel host that inserted it first wins the
    /// unique index; that is not an error.
    /// </summary>
    public static void SeedSubmitOnly(BackendConfigurationPnDbContext db)
    {
        if (db.AdhocRules.Any(r => r.Key == AdhocRuleKeys.SubmitOnly))
        {
            return;
        }

        var rule = new AdhocRule { Key = AdhocRuleKeys.SubmitOnly, Enabled = false, AppliesToAll = true };
        try
        {
            rule.Create(db).GetAwaiter().GetResult();
        }
        catch (DbUpdateException ex) when (AdhocIdempotency.IsDuplicateKey(ex))
        {
            db.Entry(rule).State = EntityState.Detached;
        }
    }

    /// <summary>The row including a removed one (the unique index covers removed rows); created when missing.</summary>
    private async Task<AdhocRule> LoadOrCreateRuleAsync()
    {
        var rule = await db.AdhocRules.FirstOrDefaultAsync(r => r.Key == AdhocRuleKeys.SubmitOnly);
        if (rule != null)
        {
            return rule;
        }

        rule = new AdhocRule { Key = AdhocRuleKeys.SubmitOnly, Enabled = false, AppliesToAll = true };
        try
        {
            await rule.Create(db);
            return rule;
        }
        catch (DbUpdateException ex) when (AdhocIdempotency.IsDuplicateKey(ex))
        {
            db.Entry(rule).State = EntityState.Detached;
            return await db.AdhocRules.SingleAsync(r => r.Key == AdhocRuleKeys.SubmitOnly);
        }
    }

    /// <summary>Full replace; a removed (rule, group) row is revived, never inserted twice (the index covers it).</summary>
    private async Task ReconcileGroupsAsync(int ruleId, List<int> groupIds)
    {
        var rows = await db.AdhocRuleGroups.Where(g => g.AdhocRuleId == ruleId).ToListAsync();
        foreach (var row in rows)
        {
            var wanted = groupIds.Contains(row.WorkerTagId);
            var live = row.WorkflowState != Constants.WorkflowStates.Removed;
            if (wanted && !live)
            {
                row.WorkflowState = Constants.WorkflowStates.Created;
                await row.Update(db);
            }
            else if (!wanted && live)
            {
                await row.Delete(db);
            }
        }

        foreach (var groupId in groupIds.Where(id => rows.All(r => r.WorkerTagId != id)))
        {
            await new AdhocRuleGroup { AdhocRuleId = ruleId, WorkerTagId = groupId }.Create(db);
        }
    }

    private async Task<AdhocRuleModel> ReadAsync()
    {
        var removed = Constants.WorkflowStates.Removed;
        var rule = await db.AdhocRules.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Key == AdhocRuleKeys.SubmitOnly && r.WorkflowState != removed);
        var model = new AdhocRuleModel
        {
            Key = AdhocRuleKeys.SubmitOnly,
            Enabled = rule?.Enabled ?? false,
            AppliesToAll = rule?.AppliesToAll ?? true,
            GroupIds = rule == null
                ? []
                : await db.AdhocRuleGroups.AsNoTracking()
                    .Where(g => g.AdhocRuleId == rule.Id && g.WorkflowState != removed)
                    .Select(g => g.WorkerTagId)
                    .OrderBy(id => id)
                    .ToListAsync(),
            OldClientInstalls30d = await OldClientInstallsAsync(),
        };
        return model;
    }

    /// <summary>The install report stores version and build apart; the header joins them as "version+build".</summary>
    private static string? WithBuild(string? version, string? build) =>
        string.IsNullOrWhiteSpace(build) || version == null || version.Contains('+')
            ? version
            : $"{version.Trim()}+{build.Trim()}";

    /// <summary>
    /// J14: distinct InstallationIds of live adhoc DeviceTokens seen in the last 30 days (LastSeenAt, else UpdatedAt)
    /// whose AppVersion is below the threshold; an unparsable version counts as old.
    /// </summary>
    private async Task<int> OldClientInstallsAsync()
    {
        var since = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime - InstallWindow;
        var threshold = await AdhocSettings.OldClientThresholdAsync(db);
        var installs = await db.DeviceTokens.AsNoTracking()
            .Where(t => t.AppId == DeviceAppIds.Adhoc && t.WorkflowState != Constants.WorkflowStates.Removed
                        && (t.LastSeenAt ?? t.UpdatedAt) >= since)
            .Select(t => new { t.InstallationId, t.AppVersion, t.AppBuild })
            .ToListAsync();
        return installs
            .Where(i => AdhocClientVersion.IsBelow(WithBuild(i.AppVersion, i.AppBuild), threshold))
            .Select(i => i.InstallationId)
            .Distinct()
            .Count();
    }
}
