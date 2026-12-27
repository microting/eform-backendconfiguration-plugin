#nullable enable
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceSharedCalendar;

/// <summary>
/// The admin side of the shared calendar (tab "Kalender", spec section 7): the properties with their sets, and one
/// property's calendar in the admin's language. Admin only through its controller; refuses with 404 while the module
/// is off, so no caller can go round <c>ComplianceModuleFilter</c>.
/// </summary>
public sealed class SharedCalendarService(
    BackendConfigurationPnDbContext dbContext,
    SharedCalendarReader reader,
    SharedCalendarCache cache,
    IUserService userService,
    TimeProvider clock,
    ILogger<SharedCalendarService> logger)
{
    internal const string ReadFailed = "SharedCalendarReadFailed";
    internal const string ExpiryInPast = "SharedCalendarExpiryInPast";
    internal const string SetNotOnProperty = "SharedCalendarSetNotOnProperty";

    private const int CodeBytes = 32;
    private const int CodeLength = 43;

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// The tab's rows: every live property with at least one live control link (paused and closed count), by name.
    /// A row's sets are the live sets of its live links, locked first, then by name; a set counts its controls (the
    /// newest generation of each main control) and those that run (<see cref="ControlEffectiveState.Running"/> or
    /// <see cref="ControlEffectiveState.RunningOutside"/>, read with the task's Status). The shown sets are
    /// <see cref="SharedCalendarReader.EffectiveSetsAsync"/> limited to the row's sets (a set whose links on the
    /// property are all removed keeps its history in the calendar, but is not shown as a set of the row). The row's
    /// <c>Link</c> is the property's live link (not withdrawn, not removed), expired or not; null while there is none.
    /// </summary>
    public async Task<OperationDataResult<List<SharedCalendarRowModel>>> ListAsync(CancellationToken ct)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);

        var links = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.Part == ControlTaskPart.Main)
            .Join(dbContext.ControlRollouts, link => link.ControlRolloutId, rollout => rollout.Id,
                (link, rollout) => new { link, rollout.ControlSetId })
            .Join(dbContext.ControlSets.Where(x => x.WorkflowState != Removed), x => x.ControlSetId, set => set.Id,
                (x, set) => new LinkInSet(x.link, set.Id, set.Name, set.IsLocked))
            .ToListAsync(ct).ConfigureAwait(false);
        var propertyIds = links.Select(x => x.Link.PropertyId).Distinct().ToList();
        var properties = await dbContext.Properties.AsNoTracking()
            .Where(x => propertyIds.Contains(x.Id) && x.WorkflowState != Removed)
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.Name, x.CHR })
            .ToListAsync(ct).ConfigureAwait(false);

        // The newest generation of each control: a control made again replaces its closed one, as in "Planlægning".
        // One control per (template, place) on a property, so a control that sits in two sets counts once: it is the
        // same physical control.
        var controls = links
            .GroupBy(x => (x.Link.PropertyId, x.Link.ControlTemplateId, x.Link.LocationKey))
            .Select(g => g.OrderByDescending(x => x.Link.Generation).ThenByDescending(x => x.Link.Id).First())
            .ToLookup(x => x.Link.PropertyId);
        var taskIds = controls.SelectMany(x => x).Select(x => x.Link.AreaRulePlanningId).Where(x => x != 0)
            .Distinct().ToList();
        var taskStatus = await dbContext.AreaRulePlannings.AsNoTracking()
            .Where(x => taskIds.Contains(x.Id) && x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.Id, x => (bool?)x.Status, ct).ConfigureAwait(false);

        var liveLinks = await dbContext.SharedCalendarLinks.AsNoTracking()
            .Where(x => propertyIds.Contains(x.PropertyId) && x.WorkflowState != Removed && x.RevokedAt == null)
            .ToListAsync(ct).ConfigureAwait(false);
        var linkOf = liveLinks.GroupBy(x => x.PropertyId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());

        var effective = await reader.EffectiveSetsAsync(propertyIds, ct).ConfigureAwait(false);
        var rows = new List<SharedCalendarRowModel>();
        foreach (var property in properties)
        {
            var sets = BuildSets(controls[property.Id], taskStatus);
            var shown = effective[property.Id];
            var rowSetIds = sets.Select(x => x.ControlSetId).ToHashSet();
            rows.Add(new SharedCalendarRowModel
            {
                PropertyId = property.Id,
                PropertyName = property.Name ?? "",
                Chr = property.CHR,
                Sets = sets,
                ShownSetIds = shown.Select(x => x.Id).Where(rowSetIds.Contains).ToList(),
                Link = linkOf.TryGetValue(property.Id, out var live) ? ToModel(live) : null
            });
        }

        return new OperationDataResult<List<SharedCalendarRowModel>>(true, rows);
    }

    /// <summary>
    /// One property's calendar from <paramref name="from"/> to <paramref name="to"/> (spec section 4), in the admin's
    /// language: the range is checked first (<see cref="SharedCalendarRange.Check"/>, 400 with its key), then read by
    /// <see cref="SharedCalendarReader.ReadAsync"/> (404 <c>SharedCalendarNotFound</c>). A failed read is logged and
    /// answers 500 <see cref="ReadFailed"/>; its reason never reaches the client.
    /// </summary>
    public async Task<OperationDataResult<SharedCalendarModel>> GetCalendarAsync(int propertyId, string? from,
        string? to, CancellationToken ct)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var today = Today();
        if (SharedCalendarRange.Check(from, to, today, out var fromDate, out var toDate) is { } refused)
        {
            throw ComplianceRequestException.BadRequest(refused);
        }

        var language = await userService.GetCurrentUserLanguage().ConfigureAwait(false);
        try
        {
            var answer = await reader.ReadAsync(propertyId, fromDate, toDate, language.Id, ct).ConfigureAwait(false);
            return new OperationDataResult<SharedCalendarModel>(true, answer);
        }
        catch (InvalidOperationException e)
        {
            logger.LogError(e, "The shared calendar of property {PropertyId} could not be read", propertyId);
            throw new ComplianceRequestException(StatusCodes.Status500InternalServerError, [ReadFailed]);
        }
    }

    /// <summary>
    /// Makes a new share link for the property, withdrawing its live one first ("Nyt link"). All in one transaction
    /// under a row lock on the property, so two parallel calls leave one live link. 404 when the property is not
    /// live or has no live control link; 400 <c>SharedCalendarDatesInvalid</c> for an end date that is not
    /// <c>yyyy-MM-dd</c> and <see cref="ExpiryInPast"/> for one before today (the end date itself still works).
    /// The link keeps the creating admin's language.
    /// </summary>
    public async Task<OperationDataResult<SharedCalendarLinkModel>> CreateLinkAsync(int propertyId,
        SharedCalendarLinkCreateModel model, CancellationToken ct)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow().UtcDateTime;
        DateTime? expiresAt = null;
        if (model.ExpiresAt != null)
        {
            if (!SharedCalendarRange.TryParse(model.ExpiresAt, out var last))
            {
                throw ComplianceRequestException.BadRequest(SharedCalendarRange.DatesInvalid);
            }

            if (last < Today())
            {
                throw ComplianceRequestException.BadRequest(ExpiryInPast);
            }

            expiresAt = ToUtcDay(last);
        }

        var language = await userService.GetCurrentUserLanguage().ConfigureAwait(false);
        var userId = userService.UserId;
        var created = await InLockedPropertyAsync(propertyId, async () =>
        {
            await RequireShareableAsync(propertyId, ct).ConfigureAwait(false);
            await WithdrawLiveAsync(propertyId, userId, now, ct).ConfigureAwait(false);
            var link = new SharedCalendarLink
            {
                PropertyId = propertyId, Code = NewCode(), LanguageId = language.Id, ExpiresAt = expiresAt,
                CreatedByUserId = userId, UpdatedByUserId = userId
            };
            await link.Create(dbContext).ConfigureAwait(false);
            return link;
        }, ct).ConfigureAwait(false);
        return new OperationDataResult<SharedCalendarLinkModel>(true, ToModel(created));
    }

    /// <summary>
    /// "Stop link": withdraws the property's live link (RevokedAt, RevokedByUserId, row removed) under the same
    /// lock. A property with no live link answers success (idempotent). 404 when the property is not live.
    /// </summary>
    public async Task<OperationResult> WithdrawLinkAsync(int propertyId, CancellationToken ct)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow().UtcDateTime;
        var userId = userService.UserId;
        await InLockedPropertyAsync(propertyId, async () =>
        {
            await WithdrawLiveAsync(propertyId, userId, now, ct).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// "Opsæt kalender": saves which control sets the property's calendar shows (spec sections 2 and 7), under the
    /// property lock. Each id must be a live set with a live main control on the property, else 400
    /// <see cref="SetNotOnProperty"/>; duplicates are ignored. Rows still chosen stay, the others are removed, and a
    /// removed row for a set chosen again is revived (the unique index allows one row per pair). An empty list
    /// removes every row, which means all sets are shown. After the commit the property's cached public answers are
    /// dropped. Answers the effective set ids after saving.
    /// </summary>
    public async Task<OperationDataResult<List<int>>> SaveSetsAsync(int propertyId, SharedCalendarSetsModel model,
        CancellationToken ct)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var wanted = (model.ControlSetIds ?? []).Distinct().ToList();
        var userId = userService.UserId;
        await InLockedPropertyAsync(propertyId, async () =>
        {
            var onProperty = await dbContext.ControlTaskLinks.AsNoTracking()
                .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed && x.Part == ControlTaskPart.Main)
                .Join(dbContext.ControlRollouts, link => link.ControlRolloutId, rollout => rollout.Id,
                    (_, rollout) => rollout.ControlSetId)
                .Join(dbContext.ControlSets.Where(x => x.WorkflowState != Removed), setId => setId, set => set.Id,
                    (_, set) => set.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            var onPropertySets = onProperty.ToHashSet();
            if (wanted.Any(x => !onPropertySets.Contains(x)))
            {
                throw ComplianceRequestException.BadRequest(SetNotOnProperty);
            }

            var rows = await dbContext.SharedCalendarSets.Where(x => x.PropertyId == propertyId)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var row in rows.Where(x => x.WorkflowState != Removed && !wanted.Contains(x.ControlSetId)))
            {
                row.UpdatedByUserId = userId;
                await row.Delete(dbContext).ConfigureAwait(false);
            }

            foreach (var setId in wanted)
            {
                var row = rows.FirstOrDefault(x => x.ControlSetId == setId);
                if (row == null)
                {
                    await new SharedCalendarSet
                    {
                        PropertyId = propertyId, ControlSetId = setId, CreatedByUserId = userId,
                        UpdatedByUserId = userId
                    }.Create(dbContext).ConfigureAwait(false);
                }
                else if (row.WorkflowState == Removed)
                {
                    row.WorkflowState = Constants.WorkflowStates.Created;
                    row.UpdatedByUserId = userId;
                    await row.Update(dbContext).ConfigureAwait(false);
                }
            }

            return true;
        }, ct).ConfigureAwait(false);
        cache.EvictProperty(propertyId);
        var shown = await reader.EffectiveSetsAsync(propertyId, ct).ConfigureAwait(false);
        return new OperationDataResult<List<int>>(true, shown.Select(x => x.Id).ToList());
    }

    /// <summary>A new code: 32 random bytes as base64url without padding (43 characters, 256 bits).</summary>
    public static string NewCode() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(CodeBytes));

    /// <summary>
    /// True for exactly 43 characters of <c>A-Z a-z 0-9 _ -</c> (no regex: <c>$</c> would let a newline in).
    /// </summary>
    public static bool IsWellFormedCode(string? code) =>
        code is { Length: CodeLength } && code.All(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
            or (>= '0' and <= '9') or '_' or '-');

    /// <summary>
    /// The live link of a code (spec section 5, step 5), one query on the unique index: not withdrawn, not removed,
    /// <c>ExpiresAt</c> null or on/after <paramref name="today"/> (the end date is the last working day), and its
    /// property live. Anything else is null. The column compares case-insensitively, so the row is matched again
    /// with an ordinal compare: a code in another case is as unknown as any other code. The unique index cannot hold
    /// two codes that differ only in case, so the query returns at most one row.
    /// </summary>
    public async Task<SharedCalendarLink?> FindLiveLinkAsync(string code, DateOnly today, CancellationToken ct)
    {
        var day = ToUtcDay(today);
        var link = await dbContext.SharedCalendarLinks.AsNoTracking()
            .Where(x => x.Code == code && x.RevokedAt == null && x.WorkflowState != Removed
                        && (x.ExpiresAt == null || x.ExpiresAt >= day)
                        && dbContext.Properties.Any(p => p.Id == x.PropertyId && p.WorkflowState != Removed))
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return link != null && string.Equals(link.Code, code, StringComparison.Ordinal) ? link : null;
    }

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction under a row lock on the property (404 when it is not live).
    /// It goes through the execution strategy, which reruns the whole delegate after a transient failure, so each
    /// attempt starts with a cleared change tracker: an entity added by a failed attempt cannot linger and be saved
    /// by the next one. The service only reads untracked, so nothing else in the scope is lost by the clear.
    /// </summary>
    private Task<T> InLockedPropertyAsync<T>(int propertyId, Func<Task<T>> work, CancellationToken ct) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await LockPropertyAsync(propertyId, ct).ConfigureAwait(false);
            var result = await work().ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        });

    /// <summary>The Copenhagen date of the clock, as the reader and the lookup count days.</summary>
    internal DateOnly Today() =>
        DateOnly.FromDateTime(ComplianceFutureTaskGuard.TodayInCopenhagen(clock.GetUtcNow().UtcDateTime));

    private static DateTime ToUtcDay(DateOnly day) =>
        DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

    /// <summary>
    /// A plain statement, not composed, so EF does not wrap it in a derived table (FOR UPDATE must stay last).
    /// No such live property: 404.
    /// </summary>
    private async Task LockPropertyAsync(int propertyId, CancellationToken ct)
    {
        var locked = await dbContext.Database
            .SqlQuery<int>($"SELECT Id AS Value FROM Properties WHERE Id = {propertyId} AND WorkflowState <> {Removed} FOR UPDATE")
            .ToListAsync(ct).ConfigureAwait(false);
        if (locked.Count == 0)
        {
            throw ComplianceRequestException.NotFound(SharedCalendarReader.NotFound);
        }
    }

    private async Task RequireShareableAsync(int propertyId, CancellationToken ct)
    {
        var hasControl = await dbContext.ControlTaskLinks.AsNoTracking()
            .AnyAsync(x => x.PropertyId == propertyId && x.WorkflowState != Removed && x.Part == ControlTaskPart.Main,
                ct).ConfigureAwait(false);
        if (!hasControl)
        {
            throw ComplianceRequestException.NotFound(SharedCalendarReader.NotFound);
        }
    }

    private async Task WithdrawLiveAsync(int propertyId, int userId, DateTime now, CancellationToken ct)
    {
        var live = await dbContext.SharedCalendarLinks
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed && x.RevokedAt == null)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var link in live)
        {
            link.RevokedAt = now;
            link.RevokedByUserId = userId;
            link.UpdatedByUserId = userId;
            await link.Delete(dbContext).ConfigureAwait(false);
        }
    }

    private static SharedCalendarLinkModel ToModel(SharedCalendarLink link) => new()
    {
        Code = link.Code,
        CreatedAt = link.CreatedAt,
        ExpiresAt = link.ExpiresAt is { } last ? SharedCalendarReader.Format(DateOnly.FromDateTime(last)) : null
    };

    /// <summary>A live main control link with the live set its rollout belongs to.</summary>
    private sealed record LinkInSet(ControlTaskLink Link, int SetId, string? SetName, bool IsLocked);

    /// <summary>A property's sets with their controls and running counts: locked first, then by name.</summary>
    private static List<SharedCalendarSetCountModel> BuildSets(IEnumerable<LinkInSet> controls,
        IReadOnlyDictionary<int, bool?> taskStatus) => controls
        .GroupBy(x => (x.SetId, x.SetName, x.IsLocked))
        .Select(g => new SharedCalendarSetCountModel
        {
            ControlSetId = g.Key.SetId,
            Name = g.Key.SetName ?? "",
            IsLocked = g.Key.IsLocked,
            ControlCount = g.Count(),
            RunningCount = g.Count(x => IsRunning(x.Link, taskStatus))
        })
        .OrderByDescending(x => x.IsLocked).ThenBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.ControlSetId)
        .ToList();

    /// <summary>Running or running outside, read with the task's Status (null when the task is removed).</summary>
    private static bool IsRunning(ControlTaskLink link, IReadOnlyDictionary<int, bool?> taskStatus) =>
        ControlEffectiveStateReader.Read(link.State, taskStatus.GetValueOrDefault(link.AreaRulePlanningId),
                link.AreaRulePlanningId != 0)
            is ControlEffectiveState.Running or ControlEffectiveState.RunningOutside;

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.ModuleOff);
        }
    }
}

/// <summary>The body of "Nyt link": the link's last working day as <c>yyyy-MM-dd</c>; null for no end.</summary>
public sealed class SharedCalendarLinkCreateModel
{
    public string? ExpiresAt { get; set; }
}

/// <summary>The body of "Opsæt kalender": the control sets the calendar shows; empty means all sets.</summary>
public sealed class SharedCalendarSetsModel
{
    public List<int> ControlSetIds { get; set; } = [];
}
