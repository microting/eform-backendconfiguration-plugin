#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;

/// <summary>
/// Publishes Microting's locked control sets (<see cref="ILockedSetSource"/>) and brings them to the shipped
/// version in place. Runs after the locked templates: a set names its templates by the templates' <c>SourceKey</c>.
/// <list type="bullet">
/// <item>Off: one flag read, then return.</item>
/// <item>On: one query compares the shipped versions with <c>SourceVersion</c>; nothing more when all are current.</item>
/// <item>A new set is inserted first, claimed (the unique <c>SourceKey</c> stops a second pod); a set that is behind
/// is claimed with one UPDATE that succeeds for one pod only (a claim older than <see cref="ClaimTimeout"/> is
/// taken over).</item>
/// <item>A template is found by its live <c>SourceKey</c> with <c>CheckListId &gt; 0</c>. A key not found is skipped,
/// logged and returned; the version is then not written, so the next startup tries again.</item>
/// <item>A set row it adds gets <c>AddedInVersion</c> = the version the file gives the row (else the shipped
/// version); a row it lists again after removing it gets the shipped version. The Miljøtilsyn version banner (E5) names
/// those rows, and a plain Miljøtilsyn run builds only the first version's rows.</item>
/// <item><c>SourceVersion</c> is written last, with the claim cleared.</item>
/// </list>
/// Never touched: rollouts, their properties and task links.
/// </summary>
public sealed class LockedSetPublisher(BackendConfigurationPnDbContext dbContext, ILockedSetSource source)
{
    internal static readonly TimeSpan ClaimTimeout = TimeSpan.FromMinutes(10);

    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;

    public async Task<LockedSetPublishResult> PublishAsync(CancellationToken ct = default)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            return new LockedSetPublishResult(0, 0, 0, []);
        }

        var definitions = source.Load();
        var keys = definitions.Select(x => x.Key).ToList();
        var published = (await dbContext.ControlSets.AsNoTracking()
                .Where(x => x.SourceKey != null && keys.Contains(x.SourceKey))
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.SourceKey).ToDictionary(g => g.Key, g => g.First());
        var pending = definitions.Where(d => !IsCurrent(published.GetValueOrDefault(d.Key), d)).ToList();
        var skipped = definitions.Count - pending.Count;
        if (pending.Count == 0)
        {
            return new LockedSetPublishResult(0, 0, skipped, []);
        }

        int created = 0, updated = 0;
        var missing = new List<string>();
        foreach (var definition in pending)
        {
            var outcome = await PublishOneAsync(definition, published.GetValueOrDefault(definition.Key), missing, ct)
                .ConfigureAwait(false);
            switch (outcome)
            {
                case true when !published.ContainsKey(definition.Key): created++; break;
                case true: updated++; break;
                default: skipped++; break;
            }
        }

        return new LockedSetPublishResult(created, updated, skipped, missing.Distinct().ToList());
    }

    private static bool IsCurrent(ControlSet? row, LockedSetDefinition definition) =>
        row != null && row.WorkflowState != Removed && row.SourceVersion >= definition.Version;

    /// <summary>False when another pod holds or created the set (nothing written).</summary>
    private async Task<bool> PublishOneAsync(LockedSetDefinition definition, ControlSet? known, List<string> missing,
        CancellationToken ct)
    {
        ControlSet row;
        if (known == null)
        {
            row = new ControlSet
            {
                Name = definition.NameDa, Description = definition.DescriptionDa ?? string.Empty, SourceKey = definition.Key,
                IsLocked = true, PublishClaimedAt = DateTime.UtcNow
            };
            if (!await TryCreateAsync(row).ConfigureAwait(false))
            {
                return false; // another pod inserted it first
            }
        }
        else
        {
            if (!await ClaimAsync(known.Id, ct).ConfigureAwait(false))
            {
                return false; // another pod holds the claim
            }

            row = await dbContext.ControlSets.SingleAsync(x => x.Id == known.Id, ct).ConfigureAwait(false);
            if (IsCurrent(row, definition))
            {
                await ReleaseClaimAsync(row.Id).ConfigureAwait(false); // finished by another pod meanwhile
                return false;
            }
        }

        try
        {
            await CompleteAsync(definition, row, missing, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            await ReleaseClaimAsync(row.Id).ConfigureAwait(false);
            throw;
        }
    }

    private async Task CompleteAsync(LockedSetDefinition definition, ControlSet row, List<string> missing,
        CancellationToken ct)
    {
        if (row.Name != definition.NameDa || row.Description != (definition.DescriptionDa ?? string.Empty) ||
            row.WorkflowState != Created || !row.IsLocked)
        {
            row.Name = definition.NameDa;
            row.Description = definition.DescriptionDa ?? string.Empty;
            row.IsLocked = true;
            row.WorkflowState = Created;
            await row.Update(dbContext).ConfigureAwait(false);
        }

        var wanted = definition.Templates.Select(x => x.TemplateKey).Distinct().ToList();
        var templateIds = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => wanted.Contains(x.SourceKey) && x.CheckListId > 0 && x.WorkflowState != Removed)
            .Select(x => new { x.SourceKey, x.Id })
            .ToDictionaryAsync(x => x.SourceKey, x => x.Id, ct).ConfigureAwait(false);
        var notFound = wanted.Where(x => !templateIds.ContainsKey(x)).ToList();
        foreach (var key in notFound)
        {
            Console.WriteLine($"LockedSetPublisher: set {definition.Key} v{definition.Version} skips template "
                              + $"{key}: it is not published yet; the next run retries");
        }

        missing.AddRange(notFound);

        var entries = await dbContext.ControlSetTemplates.Where(x => x.ControlSetId == row.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var kept = new HashSet<int>();
        foreach (var entry in definition.Templates.Where(x => templateIds.ContainsKey(x.TemplateKey)))
        {
            var templateId = templateIds[entry.TemplateKey];
            var existing = entries.FirstOrDefault(x =>
                x.ControlTemplateId == templateId && x.AppliesTo == entry.AppliesTo);
            if (existing == null)
            {
                existing = new ControlSetTemplate
                {
                    ControlSetId = row.Id, ControlTemplateId = templateId, AppliesTo = entry.AppliesTo,
                    SortOrder = entry.SortOrder, FallbackRepeatType = entry.FallbackRepeatType,
                    FallbackRepeatEvery = entry.FallbackRepeatEvery,
                    AddedInVersion = entry.AddedInVersion ?? definition.Version
                };
                await existing.Create(dbContext).ConfigureAwait(false);
            }
            else if (existing.SortOrder != entry.SortOrder || existing.FallbackRepeatType != entry.FallbackRepeatType ||
                     existing.FallbackRepeatEvery != entry.FallbackRepeatEvery || existing.WorkflowState != Created)
            {
                if (existing.WorkflowState == Removed)
                {
                    existing.AddedInVersion = definition.Version; // listed again: new to the customer in this version
                }

                existing.SortOrder = entry.SortOrder;
                existing.FallbackRepeatType = entry.FallbackRepeatType;
                existing.FallbackRepeatEvery = entry.FallbackRepeatEvery;
                existing.WorkflowState = Created;
                await existing.Update(dbContext).ConfigureAwait(false);
            }

            kept.Add(existing.Id);
        }

        // An entry the shipped file no longer lists. An entry whose template is merely not found yet is left alone.
        var listed = definition.Templates.Select(x => (x.TemplateKey, x.AppliesTo)).ToHashSet();
        var entryTemplateIds = entries.Select(x => x.ControlTemplateId).Distinct().ToList();
        var idToKey = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => entryTemplateIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.SourceKey, ct).ConfigureAwait(false);
        foreach (var entry in entries.Where(x => x.WorkflowState != Removed && !kept.Contains(x.Id)))
        {
            var key = idToKey.GetValueOrDefault(entry.ControlTemplateId);
            if (key != null && notFound.Contains(key))
            {
                continue; // its template is not found on this run: keep the entry
            }

            if (key == null || !listed.Contains((key, entry.AppliesTo)))
            {
                await entry.Delete(dbContext).ConfigureAwait(false);
            }
        }

        if (notFound.Count > 0)
        {
            await ReleaseClaimAsync(row.Id).ConfigureAwait(false);
            return; // the version stays behind; the next startup tries again
        }

        row.SourceVersion = definition.Version;
        row.PublishClaimedAt = null;
        await row.Update(dbContext).ConfigureAwait(false);
    }

    /// <summary>Inserts the row; false when another pod inserted the same SourceKey first.</summary>
    private async Task<bool> TryCreateAsync(ControlSet entity)
    {
        try
        {
            await entity.Create(dbContext).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is MySqlException
                                          { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
        {
            dbContext.Entry(entity).State = EntityState.Detached;
            return false;
        }
    }

    /// <summary>One UPDATE; true only for the pod whose UPDATE changed the row.</summary>
    private async Task<bool> ClaimAsync(int id, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var staleBefore = now - ClaimTimeout;
        return await dbContext.ControlSets
            .Where(x => x.Id == id && (x.PublishClaimedAt == null || x.PublishClaimedAt < staleBefore))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PublishClaimedAt, now), ct)
            .ConfigureAwait(false) == 1;
    }

    private async Task ReleaseClaimAsync(int id)
    {
        try
        {
            await dbContext.ControlSets.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.PublishClaimedAt, (DateTime?)null))
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Console.WriteLine($"LockedSetPublisher: releasing the claim of set {id} failed: {e.Message}");
        }
    }
}

/// <summary>What one publish run did, per set shipped.</summary>
public sealed record LockedSetPublishResult(
    int Created, int Updated, int Skipped, IReadOnlyList<string> MissingTemplateKeys);
