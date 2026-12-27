#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <inheritdoc />
/// <remarks>
/// Reads a property's control rounds through the Status tab's own reads (the scope reader and the round read), then the
/// raw answers of the rounds' cases. Every label and option text is the one in force at the end of the round's done
/// day. <c>ControlOfficeRegistrations</c> is never read: an external report shows initials only.
/// </remarks>
internal sealed class ControlReportReader(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IControlScopeReader scope,
    IControlRoundReader roundReader) : IControlReportReader
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public async Task<ControlReportData> ReadAsync(ControlReportScope reportScope, int propertyId, Language language,
        DateTime from, DateTime to, DateTime today, CancellationToken ct)
    {
        var setName = await dbContext.ControlSets.AsNoTracking().Where(x => x.Id == reportScope.SetId)
            .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "";
        var property = await dbContext.Properties.AsNoTracking().Where(x => x.Id == propertyId)
            .Select(x => new { x.Name, x.CHR, x.Address }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var controls = await scope.ReportControlsAsync(reportScope, propertyId, ct).ConfigureAwait(false);

        // A planning id held by two controls goes to the first, as the Status tab counts it.
        var owner = new Dictionary<int, int>();
        for (var i = 0; i < controls.Count; i++)
        {
            foreach (var planningId in controls[i].PlanningIds)
            {
                owner.TryAdd(planningId, i);
            }
        }

        var rounds = ControlScopeReader.Counted(await roundReader.ReadControlRoundsAsync(owner.Keys.ToHashSet(),
            [propertyId], from, to, today, ct).ConfigureAwait(false));
        var roundsOf = rounds.Where(x => owner.ContainsKey(x.PlanningId))
            .ToLookup(x => owner[x.PlanningId]);
        var caseIds = rounds.Select(x => x.MicrotingSdkCaseId).Where(x => x > 0).Distinct().ToList();

        // The ControlRuleHits of the rounds' cases (app and office alike).
        var hits = caseIds.Count == 0
            ? []
            : await dbContext.ControlRuleHits.AsNoTracking().Where(x => x.LogbookEntryId == null)
                .Where(x => caseIds.Contains(x.MicrotingSdkCaseId) && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
        var hitTaskIds = hits.Where(x => x.AdhocTaskId != null).Select(x => x.AdhocTaskId!.Value).Distinct().ToList();
        var openTaskIds = await scope.OpenTaskIdsAsync(hitTaskIds, ct).ConfigureAwait(false);
        var hitsByCase = hits.ToLookup(x => x.MicrotingSdkCaseId);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
        var projector = new ComplianceReportEformProjector(core, sdk, language, NullLogger.Instance);

        // Per template form: the answerable fields and the images (in the report's language), and the sub-controls.
        var fieldTypes = new Dictionary<int, string>();
        var imagesByCase = new Dictionary<int, List<ComplianceReportImageModel>>();
        var subControls = new Dictionary<int, List<int>>();
        foreach (var form in controls.Select((control, index) => (control, index))
                     .GroupBy(x => x.control.CheckListId))
        {
            var formCases = form.SelectMany(x => roundsOf[x.index])
                .Select(r => r.MicrotingSdkCaseId).Where(x => x > 0).Distinct().ToList();
            var projection = await projector.ProjectAsync(form.Key, formCases).ConfigureAwait(false);
            foreach (var (fieldId, type) in projection.Schema.FieldTypeById)
            {
                fieldTypes[fieldId] = type;
            }

            foreach (var (caseId, images) in projection.ImagesByCaseId)
            {
                imagesByCase[caseId] = images;
            }
        }

        foreach (var templateId in controls.Select(x => x.TemplateId).Distinct())
        {
            subControls[templateId] = (await scope.SubControlsAsync(sdk, templateId, language.Id, ct)
                .ConfigureAwait(false)).Select(x => x.FieldId).ToList();
        }

        var fieldIds = subControls.Values.SelectMany(x => x).Concat(fieldTypes.Keys).Distinct().ToList();
        var answers = await ReadAnswersAsync(sdk, fieldIds, caseIds, ct).ConfigureAwait(false);
        var labels = await LabelsAsync(sdk, fieldIds.Concat(hits.Select(x => x.FieldId)).Distinct().ToList(),
            answers, fieldTypes, language.Id, danishId, ct).ConfigureAwait(false);

        var siteIds = rounds.Where(x => x.WorkerSiteId != null).Select(x => x.WorkerSiteId!.Value).Distinct().ToList();
        var siteNames = siteIds.Count == 0
            ? []
            : await sdk.Sites.AsNoTracking().Where(x => siteIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var customs = caseIds.Count == 0
            ? []
            : await sdk.Cases.AsNoTracking().Where(x => caseIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Custom }).ToDictionaryAsync(x => x.Id, x => x.Custom, ct)
                .ConfigureAwait(false);

        var notDone = new List<ControlReportNotDone>();
        var deviations = new List<(DateTime Date, string Name, int HitId, ControlReportDeviation Deviation)>();
        var notes = new List<ControlReportNote>();
        var reportControls = new List<ControlReportControl>();
        var imageNo = 0;
        for (var i = 0; i < controls.Count; i++)
        {
            var control = controls[i];
            var subs = subControls[control.TemplateId];
            var reportRounds = new List<ControlReportRound>();
            var rowKeys = new List<ControlReportRowKey>();
            foreach (var round in roundsOf[i].OrderBy(x => x.Deadline).ThenBy(x => x.ComplianceId))
            {
                var date = round.Done ? round.DoneDate : null;
                var answered = answers.GetValueOrDefault(round.MicrotingSdkCaseId) ?? [];
                var extras = answered.Keys.Where(x => fieldTypes.ContainsKey(x) && !subs.Contains(x)).OrderBy(x => x);
                var cells = new Dictionary<ControlReportRowKey, string>();
                foreach (var fieldId in subs.Concat(extras))
                {
                    var key = new ControlReportRowKey(fieldId, labels.Label(fieldId, date));
                    rowKeys.Add(key);
                    if (answered.TryGetValue(fieldId, out var raw)
                        && labels.RenderAnswer(fieldTypes.GetValueOrDefault(fieldId), fieldId, raw, date) is { } text)
                    {
                        cells[key] = text;
                    }
                }

                var roundHits = hitsByCase[round.MicrotingSdkCaseId].ToList();
                // A deviation is a follow-up hit (the office's, or a rule's), as on the Status tab; the other rule hits
                // (photo, comment, reminder) are not. The reminder date below still reads every hit.
                var followUpHits = roundHits.Where(x => x.Action == FieldRuleAction.CreateFollowUp).ToList();
                foreach (var hit in followUpHits)
                {
                    deviations.Add((round.Deadline.Date, control.Name, hit.Id, new ControlReportDeviation(
                        round.Deadline.Date, control.Name, labels.Label(hit.FieldId, date), hit.Text,
                        hit.AdhocTaskId, hit.AdhocTaskId is { } task && openTaskIds.Contains(task))));
                }

                var comment = EventsGrpcService.ReadEventComment(customs.GetValueOrDefault(round.MicrotingSdkCaseId));
                var remindOn = roundHits.Where(x => x.RemindOn != null).Select(x => x.RemindOn).Min();
                int? noteNo = null;
                if (!string.IsNullOrEmpty(comment) || remindOn != null)
                {
                    noteNo = notes.Count + 1;
                    notes.Add(new ControlReportNote(noteNo.Value, round.Deadline.Date, control.Name,
                        string.IsNullOrEmpty(comment) ? null : comment, remindOn));
                }

                var images = imagesByCase.GetValueOrDefault(round.MicrotingSdkCaseId) ?? [];
                int? imageNumber = images.Count > 0 ? ++imageNo : null;
                if (ControlStatusAggregator.IsDue(round, today) && !round.Done)
                {
                    notDone.Add(new ControlReportNotDone(control.Name, control.AreaName, round.Deadline.Date));
                }

                reportRounds.Add(new ControlReportRound(round.ComplianceId, round.Deadline.Date, round.DoneDate,
                    round.Done,
                    round.Done && round.WorkerSiteId is { } site
                        ? ControlNaming.Initials(siteNames.GetValueOrDefault(site))
                        : null,
                    cells, followUpHits.Select(x => x.FieldId).ToHashSet(),
                    followUpHits.Where(x => x.AdhocTaskId != null).GroupBy(x => x.FieldId)
                        .ToDictionary(g => g.Key, g => g.First().AdhocTaskId!.Value),
                    noteNo, imageNumber, images));
            }

            if (reportRounds.Count == 0)
            {
                rowKeys.AddRange(subs.Select(x => new ControlReportRowKey(x, labels.Label(x, null))));
            }

            // Field display order, then first appearance (Distinct and the stable sort keep it): a renamed field gives two rows.
            var position = subs.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
            var rows = rowKeys.Distinct()
                .OrderBy(x => position.GetValueOrDefault(x.FieldId, int.MaxValue))
                .ThenBy(x => x.FieldId)
                .ToList();
            reportControls.Add(new ControlReportControl(control.LinkId, control.GroupName, control.AreaName,
                control.Name, rows, reportRounds));
        }

        var counted = ControlStatusAggregator.Count(rounds.Where(x => owner.ContainsKey(x.PlanningId)), today);
        var controlOfLink = controls.SelectMany(c => c.LinkIds.Select(l => (LinkId: l, ControlLinkId: c.LinkId)))
            .ToDictionary(x => x.LinkId, x => x.ControlLinkId);
        var openFollowUps = (await scope.OpenFollowUpsAsync(controlOfLink, ct).ConfigureAwait(false)).Values.Sum();
        var keyFigures = new ControlStatusNumbers
        {
            Done = counted.Done, Due = counted.Due, Percent = counted.Percent, NotDone = counted.NotDone,
            OpenFollowUps = openFollowUps, ControlPoints = controls.Count
        };

        return new ControlReportData(setName, property?.Name ?? "", property?.CHR, property?.Address, from, to,
            keyFigures,
            notDone.OrderBy(x => x.Date).ThenBy(x => x.ControlName, StringComparer.OrdinalIgnoreCase).ToList(),
            reportControls,
            deviations.OrderBy(x => x.Date).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.HitId).Select(x => x.Deviation).ToList(),
            notes);
    }

    /// <summary>The live answers of the cases: FieldId leads the predicate, the current row of a (case, field) wins.</summary>
    private static async Task<Dictionary<int, Dictionary<int, string>>> ReadAnswersAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> fieldIds, IReadOnlyCollection<int> caseIds, CancellationToken ct)
    {
        if (fieldIds.Count == 0 || caseIds.Count == 0)
        {
            return [];
        }

        var rows = await sdk.FieldValues.AsNoTracking()
            .Where(x => x.FieldId.HasValue && fieldIds.Contains(x.FieldId.Value)
                                           && x.CaseId.HasValue && caseIds.Contains(x.CaseId.Value)
                                           && x.WorkflowState != Removed)
            .Select(x => new { x.Id, CaseId = x.CaseId!.Value, FieldId = x.FieldId!.Value, x.Value, x.UpdatedAt })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.GroupBy(x => x.CaseId).ToDictionary(g => g.Key, g => g
            .GroupBy(x => x.FieldId)
            .ToDictionary(f => f.Key,
                f => f.OrderBy(x => x.UpdatedAt == null).ThenByDescending(x => x.UpdatedAt)
                    .ThenByDescending(x => !string.IsNullOrEmpty(x.Value)).ThenByDescending(x => x.Id)
                    .First().Value ?? ""));
    }

    /// <summary>The first non-empty text in the report's language, else the first in Danish, else empty.</summary>
    private static string PickText<T>(IEnumerable<T> rows, Func<T, int> languageOf, Func<T, string?> textOf,
        int languageId, int danishId) =>
        rows.Where(x => languageOf(x) == languageId).Select(textOf).FirstOrDefault(x => !string.IsNullOrEmpty(x))
        ?? rows.Where(x => languageOf(x) == danishId).Select(textOf).FirstOrDefault(x => !string.IsNullOrEmpty(x))
        ?? "";

    private async Task<LabelBook> LabelsAsync(MicrotingDbContext sdk, IReadOnlyCollection<int> fieldIds,
        Dictionary<int, Dictionary<int, string>> answers, Dictionary<int, string> fieldTypes, int languageId,
        int danishId, CancellationToken ct)
    {
        var book = new LabelBook();
        var wanted = new[] { languageId, danishId };
        if (fieldIds.Count > 0)
        {
            foreach (var group in (await sdk.FieldTranslations.AsNoTracking()
                         .Where(x => fieldIds.Contains(x.FieldId) && wanted.Contains(x.LanguageId)
                                                                  && x.WorkflowState != Removed)
                         .OrderBy(x => x.Id).Select(x => new { x.FieldId, x.LanguageId, x.Text })
                         .ToListAsync(ct).ConfigureAwait(false)).GroupBy(x => x.FieldId))
            {
                book.Current[group.Key] = PickText(group, x => x.LanguageId, x => x.Text, languageId, danishId);
            }

            // A row with no version or no time cannot be placed in time: it is left out.
            foreach (var group in (await sdk.FieldTranslationVersions.AsNoTracking()
                         .Where(x => fieldIds.Contains(x.FieldId) && x.LanguageId == languageId
                                                                  && x.Version != null && x.UpdatedAt != null)
                         .Select(x => new { x.FieldId, Version = x.Version!.Value, UpdatedAt = x.UpdatedAt!.Value, x.Text })
                         .ToListAsync(ct).ConfigureAwait(false)).GroupBy(x => x.FieldId))
            {
                book.Versions[group.Key] = group.Select(x => (x.Version, x.UpdatedAt, x.Text ?? "")).ToList();
            }

            foreach (var row in await sdk.Fields.AsNoTracking().Where(x => fieldIds.Contains(x.Id))
                         .Select(x => new { x.Id, x.UnitName }).ToListAsync(ct).ConfigureAwait(false))
            {
                if (!string.IsNullOrEmpty(row.UnitName))
                {
                    book.Units[row.Id] = row.UnitName;
                }
            }
        }

        var answeredValues = answers.Values.SelectMany(x => x).ToList();
        var selectFieldIds = answeredValues.Select(x => x.Key).Distinct()
            .Where(id => fieldTypes.GetValueOrDefault(id) is Constants.FieldTypes.SingleSelect
                or Constants.FieldTypes.MultiSelect).ToList();
        if (selectFieldIds.Count > 0)
        {
            // Not filtered on WorkflowState: the answer is historical (as the projector reads the options).
            var options = await sdk.FieldOptions.AsNoTracking().Where(x => selectFieldIds.Contains(x.FieldId))
                .Select(x => new { x.Id, x.FieldId, x.Key }).ToListAsync(ct).ConfigureAwait(false);
            var optionIds = options.Select(x => x.Id).ToList();
            var current = (await sdk.FieldOptionTranslations.AsNoTracking()
                    .Where(x => optionIds.Contains(x.FieldOptionId) && wanted.Contains(x.LanguageId))
                    .OrderBy(x => x.Id).Select(x => new { x.FieldOptionId, x.LanguageId, x.Text })
                    .ToListAsync(ct).ConfigureAwait(false))
                .GroupBy(x => x.FieldOptionId)
                .ToDictionary(g => g.Key, g => PickText(g, x => x.LanguageId, x => x.Text, languageId, danishId));
            var versions = (await sdk.FieldOptionTranslationVersions.AsNoTracking()
                    .Where(x => optionIds.Contains(x.FieldOptionId) && x.LanguageId == languageId
                                                                    && x.Version != null && x.UpdatedAt != null)
                    .Select(x => new { x.FieldOptionId, Version = x.Version!.Value, UpdatedAt = x.UpdatedAt!.Value, x.Text })
                    .ToListAsync(ct).ConfigureAwait(false))
                .GroupBy(x => x.FieldOptionId)
                .ToDictionary(g => g.Key, g => g.Select(x => (x.Version, x.UpdatedAt, x.Text ?? "")).ToList());
            foreach (var option in options.Where(x => x.Key != null))
            {
                book.Options.TryAdd((option.FieldId, option.Key!), (current.GetValueOrDefault(option.Id, ""),
                    versions.GetValueOrDefault(option.Id) ?? []));
            }
        }

        var entityIds = answeredValues
            .Where(x => fieldTypes.GetValueOrDefault(x.Key) is Constants.FieldTypes.EntitySearch
                or Constants.FieldTypes.EntitySelect)
            .Select(x => int.TryParse(x.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                ? id
                : (int?)null)
            .OfType<int>().Distinct().ToList();
        if (entityIds.Count > 0)
        {
            foreach (var row in await sdk.EntityItems.AsNoTracking().Where(x => entityIds.Contains(x.Id))
                         .Select(x => new { x.Id, x.Name }).ToListAsync(ct).ConfigureAwait(false))
            {
                if (!string.IsNullOrEmpty(row.Name))
                {
                    book.EntityNames[row.Id] = row.Name;
                }
            }
        }

        return book;
    }

    /// <summary>The labels, option texts and units of the fields of the rounds, resolved at a date.</summary>
    private sealed class LabelBook
    {
        internal Dictionary<int, string> Current { get; } = [];
        internal Dictionary<int, List<(int Version, DateTime UpdatedAt, string Text)>> Versions { get; } = [];
        internal Dictionary<int, string> Units { get; } = [];
        internal Dictionary<(int FieldId, string Key), (string Current, List<(int Version, DateTime UpdatedAt, string Text)> Versions)> Options { get; } = [];
        internal Dictionary<int, string> EntityNames { get; } = [];

        private readonly Dictionary<DateTime, Dictionary<(int FieldId, string Key), string>> _optionTexts = [];

        /// <summary>The field's label at the done date (the current one for a round not done).</summary>
        internal string Label(int fieldId, DateTime? doneDate)
        {
            var current = Current.GetValueOrDefault(fieldId, "");
            return doneDate is { } date && Versions.TryGetValue(fieldId, out var versions)
                ? ControlLabelHistory.LabelAt(versions, date, current)
                : current;
        }

        /// <summary>The answer as text (null for no cell): option texts and numbers as the report shows them.</summary>
        internal string? RenderAnswer(string? fieldType, int fieldId, string raw, DateTime? doneDate)
        {
            if (fieldType == null)
            {
                return null;
            }

            var text = ComplianceReportEformProjector.Render(fieldType, fieldId, raw, OptionTexts(doneDate),
                EntityNames);
            if (text == null || fieldType is not (Constants.FieldTypes.Number or Constants.FieldTypes.NumberStepper))
            {
                return text;
            }

            text = text.Replace('.', ',');
            return Units.TryGetValue(fieldId, out var unit) ? $"{text} {unit}" : text;
        }

        private Dictionary<(int FieldId, string Key), string> OptionTexts(DateTime? doneDate)
        {
            var at = doneDate?.Date ?? DateTime.MaxValue.Date;
            if (_optionTexts.TryGetValue(at, out var cached))
            {
                return cached;
            }

            var texts = new Dictionary<(int FieldId, string Key), string>();
            foreach (var (key, option) in Options)
            {
                var text = doneDate is { } date
                    ? ControlLabelHistory.LabelAt(option.Versions, date, option.Current)
                    : option.Current;
                if (!string.IsNullOrEmpty(text))
                {
                    texts[key] = text;
                }
            }

            return _optionTexts[at] = texts;
        }
    }
}
