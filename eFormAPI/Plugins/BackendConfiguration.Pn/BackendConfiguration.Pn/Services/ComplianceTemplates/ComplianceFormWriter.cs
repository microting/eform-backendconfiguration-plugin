#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldRule = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.FieldRule;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <inheritdoc />
/// <remarks>
/// Shaped like the host's visual editor (eform-angular-frontend EFormVisualEditorService: CreateVisualTemplate,
/// CreateFields, UpdateFields), with the module's own defaults: an unset Number limit stays empty (the SDK reads it
/// as no limit), a decimal comma in a limit is stored as a point, and a Date gets the host's widest range. Rows are
/// written only when something changed, so a save without changes writes no version.
/// </remarks>
public sealed class ComplianceFormWriter : IComplianceFormWriter
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public async Task<int> CreateFormAsync(MicrotingDbContext sdkDb, ComplianceFormSpec spec, bool locked,
        CancellationToken ct)
    {
        var parent = new CheckList
        {
            DisplayIndex = 0, Repeated = 1, ReviewEnabled = 0, ManualSync = 0, ExtraFieldsEnabled = 0,
            DoneButtonEnabled = 1, ApprovalEnabled = 0, MultiApproval = 0, FastNavigation = 0, DownloadEntities = 0,
            QuickSyncEnabled = 0, IsEditable = !locked, IsLocked = locked, IsHidden = true
        };
        await parent.Create(sdkDb).ConfigureAwait(false);

        var page = new CheckList
        {
            DisplayIndex = 0, ParentId = parent.Id, ReviewEnabled = 0, ExtraFieldsEnabled = 0, DoneButtonEnabled = 1,
            ApprovalEnabled = 0, IsEditable = !locked, IsLocked = locked, IsHidden = true
        };
        await page.Create(sdkDb).ConfigureAwait(false);

        var tagId = await ComplianceTemplateTag.EnsureAsync(sdkDb, ct).ConfigureAwait(false);
        await new Tagging { TagId = tagId, CheckListId = parent.Id }.Create(sdkDb).ConfigureAwait(false);

        foreach (var text in spec.Texts)
        {
            foreach (var checkListId in new[] { parent.Id, page.Id })
            {
                await new CheckListTranslation
                {
                    CheckListId = checkListId, LanguageId = text.LanguageId, Text = text.Name,
                    Description = text.Description
                }.Create(sdkDb).ConfigureAwait(false);
            }
        }

        return parent.Id;
    }

    public async Task<IReadOnlyDictionary<string, int>> UpsertFieldsAsync(MicrotingDbContext sdkDb, int checkListId,
        IReadOnlyList<ComplianceFieldSpec> fields, CancellationToken ct)
    {
        var pageId = await PageIdAsync(sdkDb, checkListId, ct).ConfigureAwait(false);
        var typeIds = await sdkDb.FieldTypes.AsNoTracking()
            .Where(x => ComplianceTemplateValidator.OfferedFieldTypes.Contains(x.Type))
            .ToDictionaryAsync(x => x.Type, x => x.Id, ct).ConfigureAwait(false);
        var existingIds = fields.Where(x => x.FieldId != null).Select(x => x.FieldId!.Value).ToList();
        var existing = await sdkDb.Fields
            .Where(x => existingIds.Contains(x.Id) && x.CheckListId == pageId && x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);

        var result = new Dictionary<string, int>();
        foreach (var spec in fields)
        {
            ct.ThrowIfCancellationRequested();
            if (!typeIds.TryGetValue(spec.FieldType, out var typeId))
            {
                throw new ArgumentException($"Field type {spec.FieldType} is not offered", nameof(fields));
            }

            Field field;
            if (spec.FieldId is { } fieldId)
            {
                field = existing.TryGetValue(fieldId, out var found)
                    ? found
                    : throw new ArgumentException($"Field {fieldId} is not on form {checkListId}", nameof(fields));
            }
            else
            {
                field = new Field
                {
                    CheckListId = pageId, ReadOnly = 0, Dummy = 0, Color = Constants.FieldColors.Default
                };
            }

            Assign(field, spec, typeId);
            if (field.Id == 0)
            {
                await field.Create(sdkDb).ConfigureAwait(false);
            }
            else if (sdkDb.Entry(field).State == EntityState.Modified)
            {
                await field.Update(sdkDb).ConfigureAwait(false);
            }

            await WriteFieldTextsAsync(sdkDb, field.Id, spec.Texts, ct).ConfigureAwait(false);
            if (ComplianceTemplateValidator.HasOptions(spec.FieldType))
            {
                await WriteOptionsAsync(sdkDb, field.Id, spec.Options, ct).ConfigureAwait(false);
            }

            result[spec.FieldKey] = field.Id;
        }

        return result;
    }

    public async Task ReplaceRulesAsync(BackendConfigurationPnDbContext pnDb, int fieldId,
        IReadOnlyList<ComplianceFieldRuleModel> rules, CancellationToken ct)
    {
        var current = await pnDb.FieldRules
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Removed)
            .OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        for (var i = 0; i < rules.Count; i++)
        {
            var wanted = rules[i];
            // C1's limit operators store their limit as a point number ("2,5" is "2.5").
            var conditionValue = ComplianceTemplateValidator.IsLimitOperator(wanted.Condition)
                ? ComplianceTemplateValidator.NormalizeLimit(wanted.ConditionValue)
                : EmptyToNull(wanted.ConditionValue);
            var actionValue = EmptyToNull(wanted.ActionValue);
            if (i >= current.Count)
            {
                await new FieldRule
                {
                    FieldId = fieldId, Condition = wanted.Condition, ConditionValue = conditionValue,
                    Action = wanted.Action, ActionValue = actionValue, DisplayIndex = i
                }.Create(pnDb).ConfigureAwait(false);
                continue;
            }

            var rule = current[i];
            if (rule.Condition == wanted.Condition && rule.ConditionValue == conditionValue &&
                rule.Action == wanted.Action && rule.ActionValue == actionValue && rule.DisplayIndex == i)
            {
                continue;
            }

            rule.Condition = wanted.Condition;
            rule.ConditionValue = conditionValue;
            rule.Action = wanted.Action;
            rule.ActionValue = actionValue;
            rule.DisplayIndex = i;
            await rule.Update(pnDb).ConfigureAwait(false);
        }

        foreach (var surplus in current.Skip(rules.Count))
        {
            await surplus.Delete(pnDb).ConfigureAwait(false);
        }
    }

    /// <summary>The form's one live child page, where the fields are.</summary>
    internal static async Task<int> PageIdAsync(MicrotingDbContext sdkDb, int checkListId, CancellationToken ct) =>
        await sdkDb.CheckLists.AsNoTracking()
            .Where(x => x.ParentId == checkListId && x.WorkflowState != Removed)
            .OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"Form {checkListId} has no page");

    private static void Assign(Field field, ComplianceFieldSpec spec, int typeId)
    {
        field.FieldTypeId = typeId;
        field.Mandatory = spec.Required ? (short)1 : (short)0;
        field.DisplayIndex = spec.DisplayIndex;
        field.FrequencyUnit = spec.FrequencyUnit;
        field.FrequencyEvery = spec.FrequencyEvery;

        var isNumber = spec.FieldType == Constants.FieldTypes.Number;
        var isDate = spec.FieldType == Constants.FieldTypes.Date;
        field.UnitName = isNumber ? EmptyToNull(spec.UnitName) : null;
        field.DecimalCount = isNumber ? spec.DecimalCount : null;
        field.MinValue = isNumber
            ? ComplianceTemplateValidator.NormalizeLimit(spec.MinValue)
            : isDate ? field.MinValue ?? DateTime.MinValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        field.MaxValue = isNumber
            ? ComplianceTemplateValidator.NormalizeLimit(spec.MaxValue)
            : isDate ? field.MaxValue ?? DateTime.MaxValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    private static async Task WriteFieldTextsAsync(MicrotingDbContext sdkDb, int fieldId,
        IReadOnlyList<ComplianceFieldTextModel> texts, CancellationToken ct)
    {
        var rows = await sdkDb.FieldTranslations
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var text in texts)
        {
            var row = rows.FirstOrDefault(x => x.LanguageId == text.LanguageId);
            if (row == null)
            {
                await new FieldTranslation
                {
                    FieldId = fieldId, LanguageId = text.LanguageId, Text = text.Label, Description = text.Description
                }.Create(sdkDb).ConfigureAwait(false);
            }
            else if (row.Text != text.Label || row.Description != text.Description)
            {
                row.Text = text.Label;
                row.Description = text.Description;
                await row.Update(sdkDb).ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteOptionsAsync(MicrotingDbContext sdkDb, int fieldId,
        IReadOnlyList<ComplianceOptionSpec> options, CancellationToken ct)
    {
        var rows = await sdkDb.FieldOptions
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var spec in options)
        {
            var displayOrder = spec.DisplayOrder.ToString(CultureInfo.InvariantCulture);
            var option = rows.FirstOrDefault(x => x.Key == spec.Key);
            if (option == null)
            {
                option = new FieldOption { FieldId = fieldId, Key = spec.Key, DisplayOrder = displayOrder };
                await option.Create(sdkDb).ConfigureAwait(false);
            }
            else if (option.DisplayOrder != displayOrder)
            {
                option.DisplayOrder = displayOrder;
                await option.Update(sdkDb).ConfigureAwait(false);
            }

            var translations = await sdkDb.FieldOptionTranslations
                .Where(x => x.FieldOptionId == option.Id && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var text in spec.Texts)
            {
                var row = translations.FirstOrDefault(x => x.LanguageId == text.LanguageId);
                if (row == null)
                {
                    await new FieldOptionTranslation
                    {
                        FieldOptionId = option.Id, LanguageId = text.LanguageId, Text = text.Text
                    }.Create(sdkDb).ConfigureAwait(false);
                }
                else if (row.Text != text.Text)
                {
                    row.Text = text.Text;
                    await row.Update(sdkDb).ConfigureAwait(false);
                }
            }
        }
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
