#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The templates of "Alle skabeloner" that miss a translation, read with the languages and the text scope of
/// <see cref="TemplateTranslationFiller"/>: the active languages other than Danish, the form's pages, its fields
/// (field groups included) and their options. A text misses its translation when it has a Danish row but no row in
/// an active target language, typically after the customer turned a language on. A row that holds the Danish text
/// (the filler's fallback when the translator failed) is not counted: nothing stored tells it apart from a word that
/// is the same in both languages ("pH", "OK"), and counting those would offer the button for ever.
/// </summary>
internal static class TemplateTranslationGaps
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The ids of the templates that miss a translation, in id order.</summary>
    internal static async Task<List<int>> FindAsync(MicrotingDbContext sdk, BackendConfigurationPnDbContext db,
        CancellationToken ct)
    {
        var languages = await sdk.Languages.AsNoTracking().Where(x => x.IsActive)
            .Select(x => new { x.Id, x.LanguageCode }).ToListAsync(ct).ConfigureAwait(false);
        var danishId = languages.FirstOrDefault(x => x.LanguageCode == TemplateTranslationFiller.DanishCode)?.Id;
        var targets = languages
            .Where(x => x.Id != danishId && !string.IsNullOrWhiteSpace(x.LanguageCode) &&
                        !TemplateTranslationFiller.IsDanish(x.LanguageCode))
            .Select(x => x.Id).ToList();
        if (danishId is not { } danish || targets.Count == 0)
        {
            return [];
        }

        // The templates "Alle skabeloner" lists: live, complete, and not a property's own points.
        var templates = await db.ControlTemplates.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.CheckListId != 0 &&
                        !db.ControlOwnPointForms.Any(f => f.ControlTemplateId == x.Id && f.WorkflowState != Removed))
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.CheckListId })
            .ToListAsync(ct).ConfigureAwait(false);
        if (templates.Count == 0)
        {
            return [];
        }

        var formIds = templates.Select(x => x.CheckListId).Distinct().ToList();
        var formOfPage = formIds.ToDictionary(x => x, x => x);
        foreach (var page in await sdk.CheckLists.AsNoTracking()
                     .Where(x => x.ParentId != null && formIds.Contains(x.ParentId.Value) && x.WorkflowState != Removed)
                     .Select(x => new { x.Id, ParentId = x.ParentId!.Value })
                     .ToListAsync(ct).ConfigureAwait(false))
        {
            formOfPage.TryAdd(page.Id, page.ParentId);
        }

        var pageIds = formOfPage.Keys.ToList();
        var formOfField = (await sdk.Fields.AsNoTracking()
                .Where(x => x.CheckListId != null && pageIds.Contains(x.CheckListId.Value) && x.WorkflowState != Removed)
                .Select(x => new { x.Id, PageId = x.CheckListId!.Value })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id, x => formOfPage[x.PageId]);
        // Fields inside field groups, level by level, as the filler finds them.
        for (var frontier = formOfField.Keys.ToList(); frontier.Count > 0;)
        {
            var parents = frontier;
            var children = await sdk.Fields.AsNoTracking()
                .Where(x => x.ParentFieldId != null && parents.Contains(x.ParentFieldId.Value) &&
                            x.WorkflowState != Removed)
                .Select(x => new { x.Id, ParentFieldId = x.ParentFieldId!.Value })
                .ToListAsync(ct).ConfigureAwait(false);
            frontier = [];
            foreach (var child in children.Where(c => !formOfField.ContainsKey(c.Id)))
            {
                formOfField[child.Id] = formOfField[child.ParentFieldId];
                frontier.Add(child.Id);
            }
        }

        var fieldIds = formOfField.Keys.ToList();
        var formOfOption = (await sdk.FieldOptions.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Removed)
                .Select(x => new { x.Id, x.FieldId })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id, x => formOfField[x.FieldId]);
        var optionIds = formOfOption.Keys.ToList();

        // The (subject, language) pairs that have a live row.
        var pageRows = (await sdk.CheckListTranslations.AsNoTracking()
                .Where(x => pageIds.Contains(x.CheckListId) && x.WorkflowState != Removed)
                .Select(x => new { x.CheckListId, x.LanguageId })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.CheckListId, x.LanguageId)).ToHashSet();
        var fieldRows = (await sdk.FieldTranslations.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Removed)
                .Select(x => new { x.FieldId, x.LanguageId })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.FieldId, x.LanguageId)).ToHashSet();
        var optionRows = (await sdk.FieldOptionTranslations.AsNoTracking()
                .Where(x => optionIds.Contains(x.FieldOptionId) && x.WorkflowState != Removed)
                .Select(x => new { x.FieldOptionId, x.LanguageId })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.FieldOptionId, x.LanguageId)).ToHashSet();

        // A subject with a Danish row but no row in one of the target languages.
        bool Misses(ILookup<int, int> subjectsOfForm, HashSet<(int, int)> rows, int formId) =>
            subjectsOfForm[formId].Any(subject => rows.Contains((subject, danish)) &&
                                                  targets.Any(target => !rows.Contains((subject, target))));

        var pagesOfForm = formOfPage.ToLookup(x => x.Value, x => x.Key);
        var fieldsOfForm = formOfField.ToLookup(x => x.Value, x => x.Key);
        var optionsOfForm = formOfOption.ToLookup(x => x.Value, x => x.Key);
        return templates
            .Where(t => Misses(pagesOfForm, pageRows, t.CheckListId) || Misses(fieldsOfForm, fieldRows, t.CheckListId) ||
                        Misses(optionsOfForm, optionRows, t.CheckListId))
            .Select(t => t.Id)
            .ToList();
    }
}
