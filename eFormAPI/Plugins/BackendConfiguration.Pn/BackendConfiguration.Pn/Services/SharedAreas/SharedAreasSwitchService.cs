#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using TailBite;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Compliance (ny)" › "Indstillinger" › "Fælles områder" (6c, spec §3): the setting
/// <see cref="SharedAreasSwitch.SettingName"/>, its preview, its runs. On links what is still unlinked, property by
/// property, each in its own shared-area write, and records a <see cref="SharedAreaSwitchRun"/>; a property that fails
/// is counted and named, and the others still run. Turning it on again reruns. Off only writes the setting: links,
/// areas and twins stay (off is lossless).
/// </summary>
public sealed class SharedAreasSwitchService(
    BackendConfigurationPnDbContext db,
    IEnumerable<ISharedAreasSwitchStep> steps,
    IUserService userService)
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int ErrorTextMax = 4000;

    public async Task<SharedAreasSwitchModel> GetAsync(CancellationToken ct = default) =>
        new()
        {
            Enabled = await SharedAreasSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false),
            LastRun = (await RunsAsync(1, ct).ConfigureAwait(false)).FirstOrDefault(x => x.FinishedAt != null)
        };

    public async Task<SharedAreasSwitchPreviewListModel> PreviewAsync(CancellationToken ct = default)
    {
        var result = new SharedAreasSwitchPreviewListModel();
        foreach (var property in await LivePropertiesAsync(ct).ConfigureAwait(false))
        {
            var preview = new SharedAreasSwitchPreviewModel { PropertyId = property.Id, PropertyName = property.Name };
            foreach (var step in steps)
            {
                var (linked, created) = await step.PreviewAsync(property.Id, ct).ConfigureAwait(false);
                preview.Linked += linked;
                preview.Created += created;
            }

            if (preview.Linked + preview.Created > 0)
            {
                result.Properties.Add(preview);
            }
        }

        return result;
    }

    public async Task<List<SharedAreasSwitchRunModel>> RunsAsync(int take = 20, CancellationToken ct = default) =>
        await db.SharedAreaSwitchRuns.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .OrderByDescending(x => x.Id).Take(take)
            .Select(x => new SharedAreasSwitchRunModel
            {
                Id = x.Id, StartedAt = x.StartedAt, FinishedAt = x.FinishedAt, StartedByUserId = x.StartedByUserId,
                Linked = x.Linked, Created = x.Created, Failed = x.Failed, ErrorText = x.ErrorText
            })
            .ToListAsync(ct).ConfigureAwait(false);

    /// <summary>On runs every step on every live property, then writes the setting; off only writes it.</summary>
    public async Task<SharedAreasSwitchModel> SetAsync(bool enabled, CancellationToken ct = default)
    {
        if (enabled)
        {
            await RunAsync(ct).ConfigureAwait(false);
        }

        await WriteSettingAsync(enabled, ct).ConfigureAwait(false);
        return await GetAsync(ct).ConfigureAwait(false);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var run = new SharedAreaSwitchRun { StartedAt = DateTime.UtcNow, StartedByUserId = userService.UserId };
        await run.Create(db).ConfigureAwait(false);
        var errors = new List<string>();
        var writer = new SharedAreaWriter(db, new TailBitePropertyLock(db));
        foreach (var property in await LivePropertiesAsync(ct).ConfigureAwait(false))
        {
            try
            {
                var (linked, created) = await writer.RunAsync(property.Id, async () =>
                {
                    var sum = (Linked: 0, Created: 0);
                    foreach (var step in steps)
                    {
                        var (l, c) = await step.RunAsync(property.Id, ct).ConfigureAwait(false);
                        sum = (sum.Linked + l, sum.Created + c);
                    }

                    return sum;
                }, ct).ConfigureAwait(false);
                run.Linked += linked;
                run.Created += created;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                run.Failed++;
                errors.Add($"{property.Name}: {e.Message}");
            }
        }

        db.ChangeTracker.Clear();
        var stored = await db.SharedAreaSwitchRuns.SingleAsync(x => x.Id == run.Id, ct).ConfigureAwait(false);
        stored.Linked = run.Linked;
        stored.Created = run.Created;
        stored.Failed = run.Failed;
        stored.ErrorText = errors.Count == 0 ? null : Truncate(string.Join("\n", errors));
        stored.FinishedAt = DateTime.UtcNow;
        await stored.Update(db).ConfigureAwait(false);
    }

    /// <summary>Upserts the setting row, as the compliance module's switch writes its own.</summary>
    private Task WriteSettingAsync(bool enabled, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            object[] parameters =
                [SharedAreasSwitch.SettingName, enabled ? "true" : "false", DateTime.UtcNow, Constants.WorkflowStates.Created];
            await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(
                @"INSERT INTO `PluginConfigurationValues`
                      (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`,
                       `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
                  SELECT {0}, {1}, {2}, {2}, 1, {3}, 0, 0 FROM DUAL
                  WHERE NOT EXISTS (
                      SELECT 1 FROM `PluginConfigurationValues` `existing`
                      WHERE `existing`.`Name` = {0})",
                parameters, ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE `PluginConfigurationValues` SET `Value` = {1}, `WorkflowState` = {3}, `UpdatedAt` = {2} "
                + "WHERE `Name` = {0}",
                parameters, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        });

    private Task<List<(int Id, string Name)>> LivePropertiesAsync(CancellationToken ct) =>
        db.Properties.AsNoTracking().Where(p => p.WorkflowState != Removed).OrderBy(p => p.Id)
            .Select(p => new ValueTuple<int, string>(p.Id, p.Name))
            .ToListAsync(ct);

    private static string Truncate(string text) => text.Length <= ErrorTextMax ? text : text[..ErrorTextMax];
}
