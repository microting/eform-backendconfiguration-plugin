#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceSharedCalendar;

/// <summary>
/// The only data source of the shared calendar (spec section 3): a property's control rounds in a range of whole
/// weeks, read from the unchanged week calendar (<see cref="IBackendConfigurationCalendarService.GetTasksForWeek"/>,
/// once per week, as the web month view asks for them) and copied field by field into
/// <see cref="SharedCalendarModel"/>. It writes nothing and reads no user: the language is given.
/// <para>"Today" is the Copenhagen date of the <see cref="TimeProvider"/>, as in parts 3 and 4.</para>
/// </summary>
public sealed class SharedCalendarReader(
    BackendConfigurationPnDbContext dbContext,
    IBackendConfigurationCalendarService calendarService,
    IEFormCoreService coreHelper,
    TimeProvider clock)
{
    internal const string NotFound = "SharedCalendarNotFound";

    private const string Removed = Constants.WorkflowStates.Removed;
    private const int RetractedStatus = 77;
    private const int MaxFolderDepth = 64;

    /// <summary>A link of the property with the live set its rollout belongs to.</summary>
    private sealed record LinkInSet(ControlTaskLink Link, ControlSet Set);

    /// <summary>The fields of a control template the answer needs.</summary>
    private sealed record TemplateFacts(int Id, int CheckListId, int? FolderId);

    /// <summary>
    /// The rounds of the property's controls from <paramref name="from"/> (a Monday) to <paramref name="to"/> (a
    /// Sunday): every generation, removed links included, in the effective sets (<see cref="EffectiveSetsAsync"/>).
    /// A compliance-row round is history and always kept; a planned round only while the control runs. A retracted
    /// round (SDK case removed with Status 77) is left out. Done is on its done date; not done and before today is
    /// missed; the rest is upcoming.
    /// </summary>
    /// <exception cref="ComplianceRequestException">404 <c>SharedCalendarNotFound</c>: no such live property.</exception>
    /// <exception cref="InvalidOperationException">
    /// A week of the week calendar failed: no part answer. Its message is for the log only. A caller maps it to
    /// <c>SharedCalendarReadFailed</c> and never sends the message to the client.
    /// </exception>
    public async Task<SharedCalendarModel> ReadAsync(int propertyId, DateOnly from, DateOnly to, int languageId,
        CancellationToken ct)
    {
        var property = await dbContext.Properties.AsNoTracking()
                           .Where(x => x.Id == propertyId && x.WorkflowState != Removed)
                           .Select(x => new { x.Name })
                           .FirstOrDefaultAsync(ct).ConfigureAwait(false)
                       ?? throw ComplianceRequestException.NotFound(NotFound);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(ComplianceFutureTaskGuard.TodayInCopenhagen(now));

        var linksInSets = (await EffectiveLinksAsync([propertyId], ct).ConfigureAwait(false))[propertyId];
        var setModels = EffectiveSets(linksInSets)
            .Select((set, i) => (set.Id, Model: new SharedCalendarSetModel { Key = i + 1, Name = set.Name ?? "" }))
            .ToList();
        var setKeys = setModels.ToDictionary(x => x.Id, x => x.Model.Key);
        var answer = new SharedCalendarModel
        {
            Property = property.Name ?? "",
            Sets = setModels.Select(x => x.Model).ToList(),
            GeneratedAt = now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            From = Format(from),
            To = Format(to)
        };

        var links = ByPlanning(linksInSets);
        if (links.Count == 0)
        {
            return answer;
        }

        var templates = await TemplatesAsync(links.Values.Select(x => x.Link.ControlTemplateId), ct)
            .ConfigureAwait(false);
        var groups = await TopFoldersAsync(templates, ct).ConfigureAwait(false);
        var names = await TemplateNamesAsync(templates, languageId, ct).ConfigureAwait(false);
        var places = await PlacesAsync(links.Values.Select(x => x.Link.PropertyLocationId), ct).ConfigureAwait(false);

        var kept = new List<(CalendarTaskResponseModel Event, LinkInSet Control, DateOnly Date)>();
        for (var monday = from; monday <= to; monday = monday.AddDays(7))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var ev in await WeekAsync(propertyId, monday, languageId).ConfigureAwait(false))
            {
                if (ev.PlanningId is not { } planningId || !links.TryGetValue(planningId, out var control)
                    || (!ev.IsFromCompliance && !Runs(control.Link, ev))
                    || !DateOnly.TryParseExact(ev.TaskDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date)
                    || date < from || date > to)
                {
                    continue;
                }

                kept.Add((ev, control, date));
            }
        }

        var retracted = await RetractedCasesAsync(kept
            .Where(x => x.Event.IsFromCompliance && x.Event.SdkCaseId is > 0)
            .Select(x => x.Event.SdkCaseId!.Value).Distinct().ToList(), ct).ConfigureAwait(false);

        answer.Entries = kept
            .Where(x => !(x.Event.IsFromCompliance && x.Event.SdkCaseId is { } caseId && retracted.Contains(caseId)))
            .Select(x => new SharedCalendarEntryModel
            {
                Date = Format(x.Date),
                Set = setKeys[x.Control.Set.Id],
                Group = groups.GetValueOrDefault(x.Control.Link.ControlTemplateId),
                Control = ControlName(x.Control.Link, names),
                Place = x.Control.Link.PropertyLocationId is { } placeId ? places.GetValueOrDefault(placeId) : null,
                State = x.Event.Completed ? SharedCalendarEntryModel.Done
                    : x.Date < today ? SharedCalendarEntryModel.Missed
                    : SharedCalendarEntryModel.Upcoming,
                DoneOn = x.Event.Completed ? Format(x.Date) : null
            })
            .OrderBy(x => x.Date, StringComparer.Ordinal)
            .ThenBy(x => x.Set)
            .ThenBy(x => x.Group ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.Control, StringComparer.Ordinal)
            .ThenBy(x => x.Place ?? "", StringComparer.Ordinal)
            .ToList();
        return answer;
    }

    /// <summary>
    /// The one rule for sets (spec section 2): with no choice saved, every live (not removed) set with a control on
    /// the property; otherwise only chosen sets (<see cref="SharedCalendarSet"/>, live rows), never an unchosen one:
    /// those with a live control on the property, else the chosen sets' history, possibly none. Ordered as the
    /// answer keys them: the locked set first, then by name.
    /// </summary>
    public async Task<IReadOnlyList<ControlSet>> EffectiveSetsAsync(int propertyId, CancellationToken ct) =>
        (await EffectiveSetsAsync([propertyId], ct).ConfigureAwait(false))[propertyId];

    /// <summary>
    /// <see cref="EffectiveSetsAsync(int, CancellationToken)"/> for many properties in two queries (the links and
    /// the chosen rows). Every asked property has an entry.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, IReadOnlyList<ControlSet>>> EffectiveSetsAsync(
        IReadOnlyCollection<int> propertyIds, CancellationToken ct) =>
        (await EffectiveLinksAsync(propertyIds, ct).ConfigureAwait(false))
        .ToDictionary(x => x.Key, x => (IReadOnlyList<ControlSet>)EffectiveSets(x.Value));

    /// <summary>
    /// Per asked property, its links (<see cref="LinksInSetsAsync"/>) limited to the effective sets: the chosen sets
    /// among them, all of them only when no choice is saved. A saved choice never widens to unchosen sets: when no
    /// chosen set has a live link left, only the chosen sets' history stays (none for a deleted set).
    /// </summary>
    private async Task<Dictionary<int, List<LinkInSet>>> EffectiveLinksAsync(IReadOnlyCollection<int> propertyIds,
        CancellationToken ct)
    {
        var ids = propertyIds.Distinct().ToList();
        var links = (await LinksInSetsAsync(ids, ct).ConfigureAwait(false)).ToLookup(x => x.Link.PropertyId);
        var chosen = (await dbContext.SharedCalendarSets.AsNoTracking()
                .Where(x => ids.Contains(x.PropertyId) && x.WorkflowState != Removed)
                .Select(x => new { x.PropertyId, x.ControlSetId })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(x => x.PropertyId, x => x.ControlSetId);
        return ids.ToDictionary(id => id, id =>
        {
            var all = links[id].ToList();
            var chosenIds = chosen[id].ToHashSet();
            if (chosenIds.Count == 0)
            {
                return all; // no choice saved: every set
            }

            // Fail closed (see summary): a chosen set counts while it has a live main control link on the property (the
            // same test the save applies); with none left, only the chosen sets' history (removed links) stays.
            var liveChosen = all.Where(x => x.Link.WorkflowState != Removed && x.Link.Part == ControlTaskPart.Main)
                .Select(x => x.Set.Id).Intersect(chosenIds).ToHashSet();
            var shown = liveChosen.Count > 0 ? liveChosen : chosenIds;
            return all.Where(x => shown.Contains(x.Set.Id)).ToList();
        });
    }

    private static List<ControlSet> EffectiveSets(IEnumerable<LinkInSet> linksInSets) => linksInSets
        .Select(x => x.Set)
        .DistinctBy(x => x.Id)
        .OrderByDescending(x => x.IsLocked).ThenBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Id)
        .ToList();

    /// <summary>
    /// Every link of the properties (every generation and state, removed links included, so history stays) whose
    /// rollout's set is live. One query.
    /// </summary>
    private async Task<List<LinkInSet>> LinksInSetsAsync(List<int> propertyIds, CancellationToken ct) =>
        await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => propertyIds.Contains(x.PropertyId))
            .Join(dbContext.ControlRollouts, link => link.ControlRolloutId, rollout => rollout.Id,
                (link, rollout) => new { link, rollout.ControlSetId })
            .Join(dbContext.ControlSets.Where(x => x.WorkflowState != Removed), x => x.ControlSetId, set => set.Id,
                (x, set) => new LinkInSet(x.link, set))
            .ToListAsync(ct).ConfigureAwait(false);

    /// <summary>The links with a planning, by planning. Should two share one, the live link of the newest generation wins.</summary>
    private static Dictionary<int, LinkInSet> ByPlanning(IEnumerable<LinkInSet> linksInSets) => linksInSets
        .Where(x => x.Link.ItemPlanningId > 0)
        .GroupBy(x => x.Link.ItemPlanningId)
        .ToDictionary(g => g.Key, g => g
            .OrderBy(x => x.Link.WorkflowState == Removed)
            .ThenByDescending(x => x.Link.Generation)
            .ThenByDescending(x => x.Link.Id)
            .First());

    /// <summary>
    /// The control's name without its place (the place is its own field): the template's name in the language, else
    /// in Danish, else the name the rollout wrote. Own points add the rollout's suffix, so they read apart from the
    /// control they follow ("vandsystem – egne punkter").
    /// </summary>
    private static string ControlName(ControlTaskLink link, Dictionary<int, string> templateNames)
    {
        if (!templateNames.TryGetValue(link.ControlTemplateId, out var name))
        {
            return link.WrittenName ?? "";
        }

        return link.Part == ControlTaskPart.OwnPoints
            ? $"{name} – {ComplianceRollouts.ControlNames.OwnPointsSuffix}"
            : name;
    }

    /// <summary>A planned round counts only while the control runs: paused, closed and not started are left out.</summary>
    private static bool Runs(ControlTaskLink link, CalendarTaskResponseModel ev) =>
        ControlEffectiveStateReader.Read(link.State, ev.Status, link.AreaRulePlanningId > 0)
            is ControlEffectiveState.Running or ControlEffectiveState.RunningOutside;

    private async Task<List<CalendarTaskResponseModel>> WeekAsync(int propertyId, DateOnly monday, int languageId)
    {
        var week = await calendarService.GetTasksForWeek(new CalendarTaskRequestModel
        {
            PropertyId = propertyId, WeekStart = Format(monday), WeekEnd = Format(monday.AddDays(6)),
            BoardIds = [], TagNames = [], SiteIds = [], WorkerTagIds = [], ActionableOnly = false,
            LanguageId = languageId
        }).ConfigureAwait(false);
        if (week is not { Success: true, Model: not null })
        {
            // For the log only: callers answer SharedCalendarReadFailed and never send this text to a client.
            throw new InvalidOperationException(
                $"The week calendar failed for the week of {Format(monday)}: {week?.Message}");
        }

        return week.Model;
    }

    private async Task<List<TemplateFacts>> TemplatesAsync(IEnumerable<int> templateIds, CancellationToken ct)
    {
        var ids = templateIds.Distinct().ToList();
        return await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new TemplateFacts(x.Id, x.CheckListId, x.ControlFolderId))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Each template's name: the text of its form in <paramref name="languageId"/>, else in Danish, as the rollout
    /// names a control's task (<c>ControlDesiredStateBuilder</c>). A template without a text is absent.
    /// </summary>
    private async Task<Dictionary<int, string>> TemplateNamesAsync(List<TemplateFacts> templates, int languageId,
        CancellationToken ct)
    {
        if (templates.Count == 0)
        {
            return [];
        }

        var formIds = templates.Select(x => x.CheckListId).Distinct().ToList();
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await sdk.Languages.AsNoTracking().Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var texts = (await sdk.CheckListTranslations.AsNoTracking()
                .Where(x => formIds.Contains(x.CheckListId) && x.WorkflowState != Removed
                            && (x.LanguageId == languageId || x.LanguageId == danishId))
                .OrderBy(x => x.Id)
                .Select(x => new { x.CheckListId, x.LanguageId, x.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .GroupBy(x => (x.CheckListId, x.LanguageId))
            .ToDictionary(g => g.Key, g => g.First().Text!.Trim());

        var result = new Dictionary<int, string>();
        foreach (var template in templates)
        {
            if ((texts.GetValueOrDefault((template.CheckListId, languageId))
                 ?? texts.GetValueOrDefault((template.CheckListId, danishId))) is { } name)
            {
                result[template.Id] = name;
            }
        }

        return result;
    }

    /// <summary>
    /// Each template's top-level <see cref="ControlFolder"/> name (walk ParentId); absent when it has none. Only the
    /// folders on the templates' paths are loaded, one level per query, at most <see cref="MaxFolderDepth"/> levels
    /// (a guard against a cycle in bad data).
    /// </summary>
    private async Task<Dictionary<int, string>> TopFoldersAsync(List<TemplateFacts> templates, CancellationToken ct)
    {
        var folders = new Dictionary<int, (int? ParentId, string Name)>();
        var wanted = templates.Select(x => x.FolderId).OfType<int>().Distinct().ToList();
        for (var level = 0; wanted.Count > 0 && level < MaxFolderDepth; level++)
        {
            var loaded = await dbContext.ControlFolders.AsNoTracking()
                .Where(x => wanted.Contains(x.Id))
                .Select(x => new { x.Id, x.ParentId, x.Name })
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var folder in loaded)
            {
                folders[folder.Id] = (folder.ParentId, folder.Name);
            }

            wanted = loaded.Select(x => x.ParentId).OfType<int>().Where(x => !folders.ContainsKey(x)).Distinct().ToList();
        }

        var result = new Dictionary<int, string>();
        foreach (var template in templates)
        {
            if (template.FolderId is not { } folderId || !folders.TryGetValue(folderId, out var folder))
            {
                continue;
            }

            for (var hops = 0; folder.ParentId is { } parentId && hops < MaxFolderDepth
                               && folders.TryGetValue(parentId, out var parent); hops++)
            {
                folder = parent;
            }

            result[template.Id] = folder.Name;
        }

        return result;
    }

    private async Task<Dictionary<int, string>> PlacesAsync(IEnumerable<int?> placeIds, CancellationToken ct)
    {
        var ids = placeIds.OfType<int>().Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return await dbContext.PropertyLocations.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
    }

    /// <summary>The cases among <paramref name="caseIds"/> that were retracted: removed with Status 77. One query.</summary>
    private async Task<HashSet<int>> RetractedCasesAsync(List<int> caseIds, CancellationToken ct)
    {
        if (caseIds.Count == 0)
        {
            return [];
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        return (await sdk.Cases.AsNoTracking()
                .Where(x => caseIds.Contains(x.Id) && x.WorkflowState == Removed && x.Status == RetractedStatus)
                .Select(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
    }

    internal static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// The range a shared calendar may be asked for (spec section 5 step 4, with the week-aligned window of Review Focus
/// 2 and ruling F2). "Today" is the Copenhagen date, as everywhere in part 5.
/// </summary>
public static class SharedCalendarRange
{
    public const string DatesInvalid = "SharedCalendarDatesInvalid";
    public const string RangeNotWeeks = "SharedCalendarRangeNotWeeks";
    public const string RangeTooLong = "SharedCalendarRangeTooLong";
    public const string RangeOutsideWindow = "SharedCalendarRangeOutsideWindow";

    /// <summary>The longest range: a six-week month grid.</summary>
    public const int MaxDays = 42;

    // ASCII digits only (\d would take any Unicode digit) and \z, not $ (which allows a trailing newline).
    private static readonly Regex DateShape = new("^[0-9]{4}-[0-9]{2}-[0-9]{2}\\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// Null when the range is valid, else its localization key. In this order: both dates <c>yyyy-MM-dd</c> and real,
    /// <paramref name="to"/> not before <paramref name="from"/> (<see cref="DatesInvalid"/>); at most
    /// <see cref="MaxDays"/> days (<see cref="RangeTooLong"/>); Monday to Sunday (<see cref="RangeNotWeeks"/>);
    /// inside <see cref="Window"/> (<see cref="RangeOutsideWindow"/>). Never throws; on a refusal both dates are default.
    /// </summary>
    public static string? Check(string? from, string? to, DateOnly today, out DateOnly fromDate, out DateOnly toDate)
    {
        fromDate = default;
        toDate = default;
        if (!TryParse(from, out var first) || !TryParse(to, out var last) || last < first)
        {
            return DatesInvalid;
        }

        if (last.DayNumber - first.DayNumber + 1 > MaxDays)
        {
            return RangeTooLong;
        }

        if (first.DayOfWeek != DayOfWeek.Monday || last.DayOfWeek != DayOfWeek.Sunday)
        {
            return RangeNotWeeks;
        }

        var (windowStart, windowEnd) = Window(today);
        if (first < windowStart || last > windowEnd)
        {
            return RangeOutsideWindow;
        }

        fromDate = first;
        toDate = last;
        return null;
    }

    /// <summary>
    /// The browse window: from the Monday of the week holding 1 January last year to the Sunday of the week holding
    /// today + 12 months. A viewer clamps its last month's grid to the window's end.
    /// </summary>
    public static (DateOnly Start, DateOnly End) Window(DateOnly today)
    {
        var start = new DateOnly(today.Year - 1, 1, 1);
        var end = today.AddMonths(12);
        return (start.AddDays(-(((int)start.DayOfWeek + 6) % 7)), end.AddDays((7 - (int)end.DayOfWeek) % 7));
    }

    /// <summary>A date as <c>yyyy-MM-dd</c> (ASCII digits, a real date); false for anything else.</summary>
    internal static bool TryParse(string? value, out DateOnly date)
    {
        date = default;
        return value != null && DateShape.IsMatch(value)
            && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}
