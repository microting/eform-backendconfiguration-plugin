#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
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
    IUserService userService,
    TimeProvider clock,
    ILogger<SharedCalendarService> logger)
{
    internal const string ReadFailed = "SharedCalendarReadFailed";

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// The tab's rows: every live property with at least one live control link (paused and closed count), by name.
    /// A row's sets are the live sets of its live links, locked first, then by name; a set counts its controls (the
    /// newest generation of each main control) and those that run (<see cref="ControlEffectiveState.Running"/> or
    /// <see cref="ControlEffectiveState.RunningOutside"/>, read with the task's Status). The shown sets are
    /// <see cref="SharedCalendarReader.EffectiveSetsAsync"/> limited to the row's sets (a set whose links on the
    /// property are all removed keeps its history in the calendar, but is not shown as a set of the row). No link
    /// before p5s2.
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

        var rows = new List<SharedCalendarRowModel>();
        foreach (var property in properties)
        {
            var sets = BuildSets(controls[property.Id], taskStatus);
            // TODO(Task 8): one query per row; batch it when EffectiveSetsAsync reads SharedCalendarSets.
            var shown = await reader.EffectiveSetsAsync(property.Id, ct).ConfigureAwait(false);
            var rowSetIds = sets.Select(x => x.ControlSetId).ToHashSet();
            rows.Add(new SharedCalendarRowModel
            {
                PropertyId = property.Id,
                PropertyName = property.Name ?? "",
                Chr = property.CHR,
                Sets = sets,
                ShownSetIds = shown.Select(x => x.Id).Where(rowSetIds.Contains).ToList()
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
        var today = DateOnly.FromDateTime(ComplianceFutureTaskGuard.TodayInCopenhagen(clock.GetUtcNow().UtcDateTime));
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
