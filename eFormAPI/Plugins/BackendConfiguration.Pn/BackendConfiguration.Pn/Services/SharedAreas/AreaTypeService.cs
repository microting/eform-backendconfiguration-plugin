#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationLocalizationService;
using ComplianceLocations;
using ComplianceTemplates;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using TailBite;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The customer's list of area types (spec §1): a name, a kind (stable, room or outdoor), default modules for new
/// areas, an eBoard colour on a stable type, and "Afslut". A change to a type writes no area and no area module row:
/// the defaults only apply when an area is created from the type.
/// </summary>
/// <remarks>
/// A name key is held by one type that is not removed, closed or not. The check runs in the write's transaction, and
/// the unique <c>LiveNameKey</c> index refuses the loser of a race, which answers the same refusal.
/// </remarks>
public sealed class AreaTypeService(
    BackendConfigurationPnDbContext db,
    IUserService userService,
    IBackendConfigurationLocalizationService localization)
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;
    private const int SortStep = 1024;
    private const int MaxNameLength = 250;

    public async Task<OperationDataResult<List<AreaTypeModel>>> IndexAsync(CancellationToken ct = default)
    {
        var types = await LiveTypes().AsNoTracking()
            .OrderBy(x => x.Kind).ThenBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new AreaTypeModel
            {
                Id = x.Id, Name = x.Name, Kind = x.Kind, Color = x.Color, SortOrder = x.SortOrder,
                ClosedAt = x.ClosedAt,
                Modules = x.Modules.Where(m => m.WorkflowState != Removed).OrderBy(m => m.Module)
                    .Select(m => m.Module).ToList()
            })
            .ToListAsync(ct).ConfigureAwait(false);

        // "Ejendomme": properties with an open area of the type; a closed area is not counted (EJ-9).
        var counts = await OpenAreas().AsNoTracking()
            .Where(x => x.AreaTypeId != null)
            .Select(x => new { AreaTypeId = x.AreaTypeId!.Value, x.PropertyId })
            .Distinct()
            .GroupBy(x => x.AreaTypeId)
            .Select(g => new { AreaTypeId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.AreaTypeId, x => x.Count, ct).ConfigureAwait(false);
        foreach (var type in types)
        {
            type.PropertyCount = counts.GetValueOrDefault(type.Id);
        }

        return new OperationDataResult<List<AreaTypeModel>>(true, types);
    }

    /// <summary>
    /// The "n navne · Bruges på n ejendomme" line: the open types, and the live properties with an open area (the root
    /// aside) of an open type. A closed type's areas are not counted, as Skallen does.
    /// </summary>
    public async Task<OperationDataResult<AreaTypeUsageModel>> UsageAsync(CancellationToken ct = default)
    {
        var typeCount = await OpenTypes().CountAsync(ct).ConfigureAwait(false);
        var propertyCount = await OpenAreas().AsNoTracking()
            .Where(x => x.AreaTypeId != null && OpenTypes().Any(t => t.Id == x.AreaTypeId))
            .Select(x => x.PropertyId).Distinct()
            .CountAsync(ct).ConfigureAwait(false);
        return new OperationDataResult<AreaTypeUsageModel>(true,
            new AreaTypeUsageModel { TypeCount = typeCount, PropertyCount = propertyCount });
    }

    public async Task<OperationDataResult<int>> CreateAsync(AreaTypeCreateModel model, CancellationToken ct = default)
    {
        // The brief's order: name, kind, name taken, colour, modules.
        var name = ValidName(model.Name);
        ValidKind(model.Kind);
        var key = AreaTypeRules.NameKey(name);

        var id = await WriteAsync(async () =>
        {
            await RequireNameFreeAsync(key, null, ct).ConfigureAwait(false);
            var color = ValidColor(model.Color, model.Kind);
            var modules = ValidModules(model.Modules ?? [], model.Kind);
            var last = await LiveTypes().Where(x => x.Kind == model.Kind)
                .MaxAsync(x => (int?)x.SortOrder, ct).ConfigureAwait(false);
            var type = new AreaType
            {
                Name = name, NameKey = key, Kind = model.Kind, Color = color, SortOrder = (last ?? 0) + SortStep
            };
            await type.Create(db).ConfigureAwait(false);
            foreach (var module in modules)
            {
                await new AreaTypeModule { AreaTypeId = type.Id, Module = module }.Create(db).ConfigureAwait(false);
            }

            return type.Id;
        }, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, id);
    }

    /// <summary>
    /// Name, colour, defaults and place in the list; a closed type may be edited. An unticked default is soft-deleted
    /// and a re-ticked one revived (one row per type and module). No area changes.
    /// </summary>
    public async Task<OperationResult> UpdateAsync(int id, AreaTypeUpdateModel model, CancellationToken ct = default)
    {
        await WriteAsync(async () =>
        {
            // Not found first, then Create's order: name, name taken, colour, modules.
            var type = await LiveTypeAsync(id, ct).ConfigureAwait(false);
            var name = ValidName(model.Name);
            var key = AreaTypeRules.NameKey(name);
            if (await NameCollidesAsync(key, type.Id, ct).ConfigureAwait(false))
            {
                // A type saved before the key also dropped "_" and "." may collide with another under today's key.
                // While its name keeps its own key (a case or spacing change), it keeps its stored key, so the pair
                // stays editable; a name of another key is refused.
                if (key != AreaTypeRules.NameKey(type.Name))
                {
                    throw ComplianceRequestException.BadRequest(AreaTypeErrors.NameTaken);
                }

                key = type.NameKey;
            }

            var color = ValidColor(model.Color, type.Kind);
            var modules = model.Modules is null ? null : ValidModules(model.Modules, type.Kind);

            type.Name = name;
            type.NameKey = key;
            type.Color = color;
            type.SortOrder = model.SortOrder;
            await type.Update(db).ConfigureAwait(false);
            if (modules is not null)
            {
                await SetModulesAsync(type.Id, modules, ct).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>"Afslut": the type stays on its areas but cannot be chosen. Closing a closed type changes nothing.</summary>
    public async Task<OperationResult> CloseAsync(int id, CancellationToken ct = default)
    {
        await WriteAsync(async () =>
        {
            // Locked, so a create from the type that read it as open commits first, or reads it closed.
            var type = await LockLiveTypeAsync(id, ct).ConfigureAwait(false);
            if (type.ClosedAt is null)
            {
                type.ClosedAt = DateTime.UtcNow;
                type.ClosedByUserId = userService.UserId;
                await type.Update(db).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationResult> ReopenAsync(int id, CancellationToken ct = default)
    {
        var type = await LiveTypeAsync(id, ct).ConfigureAwait(false);
        if (type.ClosedAt is not null || type.ClosedByUserId is not null)
        {
            type.ClosedAt = null;
            type.ClosedByUserId = null;
            await type.Update(db).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    /// <summary>
    /// Refused while a live area (the root aside) of a live property has the type: close it instead. A closed area
    /// still has the type, so it blocks too (EJ-9), although the list's count leaves it out. Removed areas, and areas of
    /// removed properties, do not block. The removed type frees its name.
    /// </summary>
    public async Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default)
    {
        await WriteAsync(async () =>
        {
            // Locked before the in-use check, so a create or a type pick that saw the type live commits first and
            // is counted, or waits and then finds the type removed.
            var type = await LockLiveTypeAsync(id, ct).ConfigureAwait(false);
            // An area on a deleted property is not counted in the list, so it does not block here; a closed one does.
            if (await LiveAreasOfLiveProperties().AnyAsync(x => x.AreaTypeId == id, ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.BadRequest(AreaTypeErrors.InUse);
            }

            var rows = await db.AreaTypeModules.Where(x => x.AreaTypeId == id && x.WorkflowState != Removed)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                await row.Delete(db).ConfigureAwait(false);
            }

            await type.Delete(db).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// A type an area may be given: not removed (else 404) and not closed (else 400). Call it inside the write's
    /// transaction: the row stays locked until the commit, so a delete or close of the type waits for the area.
    /// </summary>
    internal async Task<AreaType> RequireChoosableAsync(int id, CancellationToken ct)
    {
        var type = await LockLiveTypeAsync(id, ct).ConfigureAwait(false);
        return type.ClosedAt is null ? type : throw ComplianceRequestException.BadRequest(AreaTypeErrors.Closed);
    }

    /// <summary>The type's live default modules, in enum order.</summary>
    internal Task<List<LocationModule>> DefaultsAsync(int id, CancellationToken ct) =>
        db.AreaTypeModules.AsNoTracking().Where(x => x.AreaTypeId == id && x.WorkflowState != Removed)
            .OrderBy(x => x.Module).Select(x => x.Module).ToListAsync(ct);

    /// <summary>"Halebid er ikke slået til på ejendommen og blev ikke valgt", one sentence per skip in enum order; "" for none.</summary>
    internal string DescribeSkipped(IReadOnlyList<SkippedDefault> skipped) =>
        string.Join(". ", skipped.OrderBy(x => x.Module).Select(x => localization.GetString(
            x.Reason switch
            {
                DefaultSkip.NotOnProperty => AreaTypeErrors.DefaultNotOnProperty,
                DefaultSkip.NotForKind => AreaTypeErrors.DefaultNotForKind,
                _ => AreaTypeErrors.DefaultNotOnParent
            },
            TailBiteSharedAreaException.ModuleName(x.Module))));

    // ------------------------------------------------------------------ helpers

    private IQueryable<AreaType> LiveTypes() => db.AreaTypes.Where(x => x.WorkflowState != Removed);

    /// <summary>The live types that are not closed: the ones an area can be given.</summary>
    private IQueryable<AreaType> OpenTypes() => LiveTypes().Where(x => x.ClosedAt == null);

    /// <summary>
    /// The open areas of the live properties, the property roots aside (<see cref="SharedAreaStore.LiveAndOpen(BackendConfigurationPnDbContext, LocationModule?)"/>):
    /// what the list and the usage line count. A closed area is not counted (EJ-9).
    /// </summary>
    private IQueryable<PropertyLocation> OpenAreas() =>
        SharedAreaStore.LiveAndOpen(db).Where(x => x.Kind != PropertyLocationKind.PropertyRoot);

    /// <summary>The live areas, closed or not, the property roots aside.</summary>
    private IQueryable<PropertyLocation> LiveAreas() =>
        db.PropertyLocations.Where(x => x.WorkflowState != Removed && x.Kind != PropertyLocationKind.PropertyRoot);

    /// <summary>The live areas of the live properties, closed or not: what refuses a delete.</summary>
    private IQueryable<PropertyLocation> LiveAreasOfLiveProperties() =>
        LiveAreas().Where(x => db.Properties.Any(p => p.Id == x.PropertyId && p.WorkflowState != Removed));

    /// <summary>A type that is not removed (tracked), or 404.</summary>
    private async Task<AreaType> LiveTypeAsync(int id, CancellationToken ct) =>
        await LiveTypes().FirstOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(AreaTypeErrors.NotFound);

    /// <summary>
    /// A type that is not removed, read <c>FOR UPDATE</c> (tracked), or 404. Only inside a transaction. A locking read
    /// sees the latest committed row whatever the transaction's snapshot. Not composed (no First/Any), so the locking
    /// clause stays the outermost statement.
    /// </summary>
    private async Task<AreaType> LockLiveTypeAsync(int id, CancellationToken ct)
    {
        var locked = await db.AreaTypes
            .FromSql($"SELECT * FROM AreaTypes WHERE Id = {id} AND WorkflowState <> {Removed} FOR UPDATE")
            .ToListAsync(ct).ConfigureAwait(false);
        return locked.Count == 1 ? locked[0] : throw ComplianceRequestException.NotFound(AreaTypeErrors.NotFound);
    }

    private async Task RequireNameFreeAsync(string key, int? ownId, CancellationToken ct)
    {
        if (await NameCollidesAsync(key, ownId, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.BadRequest(AreaTypeErrors.NameTaken);
        }
    }

    /// <summary>
    /// Whether another type that is not removed holds the key: as stored, or as its name gives it today. A key stored
    /// before <see cref="AreaTypeRules.NameKey"/> also dropped "_" and "." is out of date, so the stored keys alone
    /// would let "Fare_stald" in next to "Farestald". The list is the customer's types: small enough to read whole.
    /// </summary>
    private async Task<bool> NameCollidesAsync(string key, int? ownId, CancellationToken ct)
    {
        var others = await LiveTypes().AsNoTracking().Where(x => x.Id != ownId)
            .Select(x => new { x.Name, x.NameKey }).ToListAsync(ct).ConfigureAwait(false);
        return others.Any(x => x.NameKey == key || AreaTypeRules.NameKey(x.Name) == key);
    }

    /// <summary>Revives or adds a row for every wanted module and soft-deletes the live rows of the others.</summary>
    private async Task SetModulesAsync(int typeId, IReadOnlyCollection<LocationModule> wanted, CancellationToken ct)
    {
        var rows = await db.AreaTypeModules.Where(x => x.AreaTypeId == typeId).ToListAsync(ct).ConfigureAwait(false);
        foreach (var row in rows)
        {
            var live = row.WorkflowState != Removed;
            if (live && !wanted.Contains(row.Module))
            {
                await row.Delete(db).ConfigureAwait(false);
            }
            else if (!live && wanted.Contains(row.Module))
            {
                row.WorkflowState = Created;
                await row.Update(db).ConfigureAwait(false);
            }
        }

        foreach (var module in wanted.Except(rows.Select(x => x.Module)))
        {
            await new AreaTypeModule { AreaTypeId = typeId, Module = module }.Create(db).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The database part of a write, in one transaction under the execution strategy (which may run it again on a
    /// clean change tracker). The unique name index refusing the loser of a race answers <see cref="AreaTypeErrors.NameTaken"/>.
    /// </summary>
    private async Task<T> WriteAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                var result = await work().ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return result;
            }).ConfigureAwait(false);
        }
        catch (DbUpdateException e) when (e.InnerException is MySqlException
                                          { ErrorCode: MySqlErrorCode.DuplicateKeyEntry } duplicate
                                          && duplicate.Message.Contains("LiveNameKey", StringComparison.Ordinal))
        {
            db.ChangeTracker.Clear();
            throw ComplianceRequestException.BadRequest(AreaTypeErrors.NameTaken);
        }
    }

    /// <summary>As <see cref="WriteAsync{T}"/>, for a write that answers nothing.</summary>
    private Task WriteAsync(Func<Task> work, CancellationToken ct) =>
        WriteAsync(async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, ct);

    private static string ValidName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        return trimmed.Length is > 0 and <= MaxNameLength && AreaTypeRules.NameKey(trimmed).Length > 0
            ? trimmed
            : throw ComplianceRequestException.BadRequest(AreaTypeErrors.NameInvalid);
    }

    /// <summary>A stable, a room or an outdoor area (part 3's refusal key).</summary>
    private static void ValidKind(PropertyLocationKind kind)
    {
        if (!AreaTypeRules.IsTypeKind(kind))
        {
            throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.KindInvalid);
        }
    }

    /// <summary>A palette colour, and only on a stable type.</summary>
    private static string? ValidColor(string? color, PropertyLocationKind kind)
    {
        var normalised = AreaTypeRules.NormaliseColor(color);
        return normalised is null || kind == PropertyLocationKind.Stable
            ? normalised
            : throw ComplianceRequestException.BadRequest(AreaTypeErrors.ColorInvalid);
    }

    /// <summary>The wanted defaults, distinct and in enum order, each one the kind may carry.</summary>
    private static List<LocationModule> ValidModules(IEnumerable<LocationModule> modules, PropertyLocationKind kind)
    {
        var wanted = modules.Distinct().Order().ToList();
        if (wanted.Except(AreaTypeRules.AllowedDefaults(kind)).Any())
        {
            throw ComplianceRequestException.BadRequest(AreaTypeErrors.ModuleNotAllowed);
        }

        return wanted;
    }
}
