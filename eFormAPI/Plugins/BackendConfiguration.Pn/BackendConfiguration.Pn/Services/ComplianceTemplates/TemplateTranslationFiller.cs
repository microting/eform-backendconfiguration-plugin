#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions.Translation;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <inheritdoc />
/// <remarks>
/// Targets are the active SDK languages other than Danish; Danish is recognised by its language code, never
/// by id. The translator is the host's ITranslationService, resolved per call and optional, as in
/// TaskTranslationFiller. A text is written when its language has no row yet (translation, or the Danish text
/// when there is none) or when its Danish text changed (only with a successful translation). A text with a
/// live ControlTranslationEdit marker is never written.
/// </remarks>
public class TemplateTranslationFiller(IServiceProvider serviceProvider, ILogger<TemplateTranslationFiller> logger)
    : ITemplateTranslationFiller
{
    internal const string DanishCode = "da";

    private sealed record Target(int Id, string Code);

    private Func<string, string, Task<OperationDataResult<string>>>? _translatorOverride;
    private bool _hasOverride;

    /// <summary>Tests: replaces the host's translator (null stands for a host without one).</summary>
    internal TemplateTranslationFiller(Func<string, string, Task<OperationDataResult<string>>>? translator,
        ILogger<TemplateTranslationFiller> logger) : this(new ServiceCollection().BuildServiceProvider(), logger)
    {
        _translatorOverride = translator;
        _hasOverride = true;
    }

    public async Task<TemplateTranslationResult> FillAsync(MicrotingDbContext sdkDb,
        BackendConfigurationPnDbContext pnDb, int controlTemplateId,
        IReadOnlySet<(ControlTextKind Kind, int SubjectId)>? changedDanishSubjects, CancellationToken ct = default)
    {
        var parentId = await pnDb.ControlTemplates
            .Where(x => x.Id == controlTemplateId && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .Select(x => x.CheckListId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (parentId == 0)
        {
            return new TemplateTranslationResult(0, 0, false);
        }

        var languages = await sdkDb.Languages.Where(x => x.IsActive).ToListAsync(ct).ConfigureAwait(false);
        var danishId = languages.FirstOrDefault(x => x.LanguageCode == DanishCode)?.Id;
        if (danishId == null)
        {
            return new TemplateTranslationResult(0, 0, false);
        }

        var targets = languages
            .Where(x => x.Id != danishId && !string.IsNullOrWhiteSpace(x.LanguageCode) && !IsDanish(x.LanguageCode))
            .Select(x => new Target(x.Id, x.LanguageCode))
            .ToList();

        var marked = (await pnDb.ControlTranslationEdits
                .Where(x => x.ControlTemplateId == controlTemplateId &&
                            x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
                .Select(x => new { x.LanguageId, x.TextKind, x.SubjectId })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.LanguageId, x.TextKind, x.SubjectId))
            .ToHashSet();

        var translator = new TemplateTextTranslator(
            _hasOverride ? _translatorOverride : ResolveTranslator(), logger);
        var translated = 0;
        var fellBack = 0;
        var untranslated = 0;

        // Decides one text of one target language: whether to write, and what.
        async Task<(bool Write, string? Value)> Decide(ControlTextKind kind, int subjectId, Target target,
            string? danish, bool rowExists)
        {
            if (marked.Contains((target.Id, kind, subjectId)))
            {
                return (false, null);
            }

            var changed = changedDanishSubjects == null || changedDanishSubjects.Contains((kind, subjectId));
            if (rowExists && !changed)
            {
                return (false, null);
            }

            if (string.IsNullOrWhiteSpace(danish))
            {
                return (true, danish);
            }

            var result = await translator.TranslateAsync(danish, target.Code).ConfigureAwait(false);
            if (result != null)
            {
                translated++;
                return (true, result);
            }

            if (translator.Available)
            {
                untranslated++;
            }

            if (rowExists)
            {
                return (false, null);
            }

            fellBack++;
            return (true, danish);
        }

        // Form pages: the parent (name and description are translated) and its child pages (Danish copy).
        var pageIds = await sdkDb.CheckLists
            .Where(x => x.ParentId == parentId && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        pageIds.Insert(0, parentId);

        var pageRows = (await sdkDb.CheckListTranslations
                .Where(x => pageIds.Contains(x.CheckListId) && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => (x.CheckListId, x.LanguageId))
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var pageId in pageIds)
        {
            if (!pageRows.TryGetValue((pageId, danishId.Value), out var danishPage))
            {
                continue;
            }

            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();
                pageRows.TryGetValue((pageId, target.Id), out var row);
                var exists = row != null;
                var name = pageId == parentId
                    ? await Decide(ControlTextKind.TemplateName, pageId, target, danishPage.Text, exists)
                        .ConfigureAwait(false)
                    : (exists ? (false, null) : (true, danishPage.Text));
                var description = pageId == parentId
                    ? await Decide(ControlTextKind.TemplateDescription, pageId, target, danishPage.Description,
                        exists).ConfigureAwait(false)
                    : (exists ? (false, null) : (true, danishPage.Description));

                if (row == null)
                {
                    await new CheckListTranslation
                    {
                        CheckListId = pageId, LanguageId = target.Id, Text = name.Item2,
                        Description = description.Item2
                    }.Create(sdkDb).ConfigureAwait(false);
                }
                else if (name.Item1 || description.Item1)
                {
                    if (name.Item1) row.Text = name.Item2;
                    if (description.Item1) row.Description = description.Item2;
                    await row.Update(sdkDb).ConfigureAwait(false);
                }
            }
        }

        // Fields: those on the form's pages and, through ParentFieldId, those inside field groups.
        var fieldIds = await sdkDb.Fields
            .Where(x => x.CheckListId != null && pageIds.Contains(x.CheckListId.Value) &&
                        x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var frontier = fieldIds;
        while (frontier.Count > 0)
        {
            var parents = frontier;
            frontier = await sdkDb.Fields
                .Where(x => x.ParentFieldId != null && parents.Contains(x.ParentFieldId.Value) &&
                            !fieldIds.Contains(x.Id) && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
                .Select(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            fieldIds.AddRange(frontier);
        }

        var fieldRows = (await sdkDb.FieldTranslations
                .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => (x.FieldId, x.LanguageId))
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var fieldId in fieldIds)
        {
            if (!fieldRows.TryGetValue((fieldId, danishId.Value), out var danishField))
            {
                continue;
            }

            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();
                fieldRows.TryGetValue((fieldId, target.Id), out var row);
                var exists = row != null;
                var label = await Decide(ControlTextKind.FieldLabel, fieldId, target, danishField.Text, exists)
                    .ConfigureAwait(false);
                var description = await Decide(ControlTextKind.FieldDescription, fieldId, target,
                    danishField.Description, exists).ConfigureAwait(false);

                if (row == null)
                {
                    await new FieldTranslation
                    {
                        FieldId = fieldId, LanguageId = target.Id, Text = label.Value,
                        Description = description.Value, DefaultValue = danishField.DefaultValue
                    }.Create(sdkDb).ConfigureAwait(false);
                }
                else if (label.Write || description.Write)
                {
                    if (label.Write) row.Text = label.Value;
                    if (description.Write) row.Description = description.Value;
                    await row.Update(sdkDb).ConfigureAwait(false);
                }
            }
        }

        // Options of those fields.
        var optionIds = await sdkDb.FieldOptions
            .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var optionRows = (await sdkDb.FieldOptionTranslations
                .Where(x => optionIds.Contains(x.FieldOptionId) &&
                            x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => (x.FieldOptionId, x.LanguageId))
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var optionId in optionIds)
        {
            if (!optionRows.TryGetValue((optionId, danishId.Value), out var danishOption))
            {
                continue;
            }

            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();
                optionRows.TryGetValue((optionId, target.Id), out var row);
                var text = await Decide(ControlTextKind.OptionText, optionId, target, danishOption.Text, row != null)
                    .ConfigureAwait(false);

                if (row == null)
                {
                    await new FieldOptionTranslation
                    {
                        FieldOptionId = optionId, LanguageId = target.Id, Text = text.Value
                    }.Create(sdkDb).ConfigureAwait(false);
                }
                else if (text.Write)
                {
                    row.Text = text.Value;
                    await row.Update(sdkDb).ConfigureAwait(false);
                }
            }
        }

        return new TemplateTranslationResult(translated, fellBack, translator.Stopped) { Untranslated = untranslated };
    }

    /// <summary>
    /// The host's translator, or null when the host has none: not registered, not configured, or an
    /// eFormApi.BasePn too old to know the type (the type is touched only inside ResolveFromHost).
    /// </summary>
    private Func<string, string, Task<OperationDataResult<string>>>? ResolveTranslator()
    {
        try
        {
            return ResolveFromHost(serviceProvider);
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException
                                      or MissingMethodException)
        {
            logger.LogWarning(e, "TemplateTranslationFiller: the host provides no translation service");
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Func<string, string, Task<OperationDataResult<string>>>? ResolveFromHost(
        IServiceProvider serviceProvider)
    {
        var service = serviceProvider.GetService<ITranslationService>();
        if (service is not { IsConfigured: true })
        {
            return null;
        }

        return (text, targetCode) => service.TranslateText(text, DanishCode, targetCode);
    }

    internal static bool IsDanish(string code) =>
        string.Equals(code.Split('-')[0], DanishCode, StringComparison.OrdinalIgnoreCase);
}
