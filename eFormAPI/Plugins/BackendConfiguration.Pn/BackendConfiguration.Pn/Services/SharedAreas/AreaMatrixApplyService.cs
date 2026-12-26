#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationLocalizationService;
using ComplianceLocations;
using ComplianceTemplates;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Sentry;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Godkend og overfør" on "Ejendomme › Opsætning" (N3, E1, E3, E7): writes the browser draft's changed cells. Every
/// add is the create-from-type path and every remove is R3's close, which never closes a control. Each property is one
/// write (<see cref="SharedLocationService.RunInWriteAsync{T}"/>); each cell runs under a savepoint, so a refused cell
/// leaves the property's other cells written. A cell whose count is no longer the one the draft saw is refused, so a
/// stale draft cannot add or close more than it meant to.
/// </summary>
public sealed class AreaMatrixApplyService(
    BackendConfigurationPnDbContext db,
    SharedLocationService shared,
    AreaTypeService types,
    IUserService userService,
    IBackendConfigurationLocalizationService localization)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The most cells one apply may carry.</summary>
    public const int MaxChanges = 5000;

    /// <summary>The most areas of one type a cell may hold.</summary>
    public const int MaxCellCount = 20;

    /// <summary>
    /// Whose draft this is: the first 16 hex digits of SHA-256 over the tenant's database name and the user. It only
    /// keeps the drafts of two users or tenants in one browser apart; it is no security boundary.
    /// </summary>
    public string DraftScope()
    {
        var raw = $"{db.Database.GetDbConnection().Database}:{userService.UserId}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16].ToLowerInvariant();
    }

    public async Task<AreaMatrixApplyResult> ApplyAsync(AreaMatrixApplyModel model, CancellationToken ct = default)
    {
        var changes = model.Changes ?? [];
        if (changes.Count > MaxChanges)
        {
            throw ComplianceRequestException.BadRequest(AreaMatrixErrors.TooManyChanges);
        }

        if (changes.GroupBy(x => (x.PropertyId, x.TypeId)).Any(g => g.Count() > 1))
        {
            throw ComplianceRequestException.BadRequest(AreaMatrixErrors.DuplicateCell);
        }

        var result = new AreaMatrixApplyResult();
        foreach (var property in changes.GroupBy(x => x.PropertyId).OrderBy(g => g.Key))
        {
            // Type id order: two applies take the type row locks of the create path in the same order.
            var cells = property.OrderBy(x => x.TypeId).ToList();
            PropertyOutcome outcome;
            try
            {
                outcome = await shared.RunInWriteAsync(property.Key, () => ApplyPropertyAsync(property.Key, cells, ct), ct)
                    .ConfigureAwait(false);
            }
            catch (ComplianceRequestException e)
            {
                outcome = PropertyOutcome.AllRefused(cells, e.ErrorKeys);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                SentrySdk.CaptureException(e);
                outcome = PropertyOutcome.AllRefused(cells, [ComplianceTemplateErrors.UnexpectedError]);
            }

            result.Applied.AddRange(outcome.Applied);
            result.Refused.AddRange(outcome.Refused);
        }

        result.Added = result.Applied.Sum(x => x.Added);
        result.Closed = result.Applied.Sum(x => x.Closed);
        foreach (var refusal in result.Refused)
        {
            refusal.Message = string.Join(" ", refusal.Reason.Split(',').Select(localization.GetString));
        }

        return result;
    }

    /// <summary>The cells of one property, inside its write. Builds its lists afresh, as the writer may run it again.</summary>
    private async Task<PropertyOutcome> ApplyPropertyAsync(int propertyId, List<AreaMatrixChangeModel> cells,
        CancellationToken ct)
    {
        // The apply's own lock: two applies on one property run one after the other, so the second re-reads the counts.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT `Id` FROM `Properties` WHERE `Id` = {propertyId} FOR UPDATE", ct).ConfigureAwait(false);
        if (!await db.Properties.AnyAsync(x => x.Id == propertyId && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            return PropertyOutcome.AllRefused(cells, [ComplianceLocationErrors.PropertyNotFound]);
        }

        var outcome = new PropertyOutcome();
        var transaction = db.Database.CurrentTransaction
                          ?? throw new InvalidOperationException("The property's write holds no transaction.");
        for (var i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var savepoint = $"cell{i}";
            await transaction.CreateSavepointAsync(savepoint, ct).ConfigureAwait(false);
            try
            {
                if (await ApplyCellAsync(propertyId, cell, ct).ConfigureAwait(false) is { } applied)
                {
                    outcome.Applied.Add(applied);
                }
            }
            catch (Exception e) when (e is CellRefusal or ComplianceRequestException)
            {
                await RollBackCellAsync(transaction, savepoint, ct).ConfigureAwait(false);
                outcome.Refused.Add(e is CellRefusal refusal
                    ? Refused(cell, refusal.ErrorKeys, refusal.Detail)
                    : Refused(cell, ((ComplianceRequestException)e).ErrorKeys, ""));
            }
        }

        return outcome;
    }

    /// <summary>Undoes the cell's writes and forgets what the tracker holds of them: every cell re-reads what it checks.</summary>
    private async Task RollBackCellAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        string savepoint, CancellationToken ct)
    {
        await transaction.RollbackToSavepointAsync(savepoint, ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
    }

    /// <summary>One cell: null when it already is as the draft wants.</summary>
    private async Task<AreaMatrixAppliedCell?> ApplyCellAsync(int propertyId, AreaMatrixChangeModel cell,
        CancellationToken ct)
    {
        if (cell.TargetCount is < 0 or > MaxCellCount)
        {
            throw new CellRefusal(AreaMatrixErrors.TargetInvalid);
        }

        var type = await db.AreaTypes.AsNoTracking()
                       .FirstOrDefaultAsync(x => x.Id == cell.TypeId && x.WorkflowState != Removed, ct)
                       .ConfigureAwait(false)
                   ?? throw new CellRefusal(AreaTypeErrors.NotFound);
        if (type.ClosedAt is not null)
        {
            throw new CellRefusal(AreaTypeErrors.Closed);
        }

        var areas = await AreaMatrixService.CellAreas(db, propertyId, type.Id).ToListAsync(ct).ConfigureAwait(false);
        if (areas.Count != cell.ExpectedCount)
        {
            throw new CellRefusal(AreaMatrixErrors.CountChanged);
        }

        var closeIds = cell.CloseLocationIds ?? [];
        if (cell.TargetCount == areas.Count && closeIds.Count == 0)
        {
            return null;
        }

        var applied = new AreaMatrixAppliedCell { PropertyId = propertyId, TypeId = type.Id };
        if (cell.TargetCount > areas.Count)
        {
            if (closeIds.Count > 0)
            {
                throw new CellRefusal(AreaMatrixErrors.ChooseArea);
            }

            var skipped = new HashSet<SkippedDefault>();
            for (var n = areas.Count; n < cell.TargetCount; n++)
            {
                var name = await NextNameAsync(propertyId, type.Id, type.Name, ct).ConfigureAwait(false);
                var (_, skips) = await shared.CreateFromTypeInWriteAsync(propertyId, type.Id,
                    new SharedLocationCreateModel { ParentId = null, Kind = type.Kind, Name = name }, ct)
                    .ConfigureAwait(false);
                skipped.UnionWith(skips);
                applied.Added++;
            }

            applied.Note = types.DescribeSkipped(skipped.ToList());
            return applied;
        }

        foreach (var area in ClosingAreas(areas, cell.TargetCount, closeIds))
        {
            try
            {
                // Live controls answer first, as the single "Afslut" asks them before its write.
                if (await shared.HasLiveControlsAsync(propertyId, area.Id, ct).ConfigureAwait(false))
                {
                    throw ComplianceRequestException.Conflict(ComplianceLocationErrors.HasLiveControls);
                }

                await shared.CloseInWriteAsync(propertyId, area.Id, ct).ConfigureAwait(false);
            }
            catch (ComplianceRequestException e)
            {
                throw new CellRefusal(e.ErrorKeys, area.Name);
            }

            applied.Closed++;
        }

        return applied;
    }

    /// <summary>
    /// The areas a lower count closes: those the draft chose, which must be distinct, exactly as many as the count goes
    /// down and all in the cell; without a choice, a cell of one area closes it, and a cell of 2 or more asks (E3).
    /// </summary>
    private static List<AreaMatrixCellAreaModel> ClosingAreas(List<AreaMatrixCellAreaModel> areas, int targetCount,
        List<int> closeIds)
    {
        var needed = areas.Count - targetCount;
        if (closeIds.Count == 0)
        {
            return areas.Count == 1 && needed == 1 ? areas : throw new CellRefusal(AreaMatrixErrors.ChooseArea);
        }

        var chosen = areas.Where(x => closeIds.Contains(x.Id)).ToList();
        if (closeIds.Distinct().Count() != closeIds.Count || closeIds.Count != needed || chosen.Count != needed)
        {
            throw new CellRefusal(AreaMatrixErrors.ChooseArea);
        }

        return chosen;
    }

    /// <summary>
    /// The Betegnelse helper's name for the next area of the type at the top (E1): over every non-removed area with no
    /// parent, open or closed (a closed area keeps its name), and the cell's areas, which may hang below the Halebid root
    /// or a closed parent. Area 1 is never renamed.
    /// </summary>
    private async Task<string> NextNameAsync(int propertyId, int typeId, string typeName, CancellationToken ct)
    {
        var siblings = await db.PropertyLocations.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed
                        && x.Kind != PropertyLocationKind.PropertyRoot && x.ParentId == null)
            .Select(x => x.Name)
            .ToListAsync(ct).ConfigureAwait(false);
        var inCell = await AreaMatrixService.CellAreas(db, propertyId, typeId).Select(x => x.Name)
            .ToListAsync(ct).ConfigureAwait(false);
        var hasType = await db.PropertyLocations.AsNoTracking()
            .AnyAsync(x => x.PropertyId == propertyId && x.AreaTypeId == typeId && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false);
        return AreaDesignation.WithDesignation(typeName,
            AreaDesignation.Suggest(typeName, siblings.Concat(inCell), hasType));
    }

    private static AreaMatrixRefusedCell Refused(AreaMatrixChangeModel cell, IReadOnlyList<string> keys, string detail) =>
        new() { PropertyId = cell.PropertyId, TypeId = cell.TypeId, Reason = string.Join(",", keys), Detail = detail };

    /// <summary>A refused cell: the reasons, and the area that refused, if one did.</summary>
    private sealed class CellRefusal(IReadOnlyList<string> errorKeys, string detail = "")
        : Exception(string.Join(", ", errorKeys))
    {
        public CellRefusal(string errorKey) : this([errorKey])
        {
        }

        public IReadOnlyList<string> ErrorKeys { get; } = errorKeys;
        public string Detail { get; } = detail;
    }

    private sealed class PropertyOutcome
    {
        public List<AreaMatrixAppliedCell> Applied { get; } = new();
        public List<AreaMatrixRefusedCell> Refused { get; } = new();

        public static PropertyOutcome AllRefused(IEnumerable<AreaMatrixChangeModel> cells, IReadOnlyList<string> keys)
        {
            var outcome = new PropertyOutcome();
            outcome.Refused.AddRange(cells.Select(x => Refused(x, keys, "")));
            return outcome;
        }
    }
}
