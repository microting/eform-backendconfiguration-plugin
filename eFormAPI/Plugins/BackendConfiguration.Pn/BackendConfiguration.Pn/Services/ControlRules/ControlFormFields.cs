#nullable enable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <inheritdoc />
/// <remarks>
/// Not cached, within or across requests: a caller reads the distinct field ids of one request once, and a template
/// saved or a switch turned off shows on the next read.
/// </remarks>
public sealed class ControlFormFields(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper) : IControlFormFields
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private static readonly IReadOnlyDictionary<int, ControlFieldFacts> NoFacts =
        new Dictionary<int, ControlFieldFacts>();

    private static readonly IReadOnlyDictionary<int, string> NoStamps = new Dictionary<int, string>();

    /// <remarks>
    /// The queries: the fields with their type, page root and (with rules) the options the wire sends (SDK); the
    /// control-template roots (<see cref="ControlTemplateCheckLists"/>); with rules, the live rules of the control
    /// fields (FieldRules), skipped when no field is a control field.
    /// <para>The options are the SDK's own <c>KeyValuePairList</c> join (SqlController: live FieldOptions joined to
    /// their FieldOptionTranslations in the language, one entry per translation row), sorted as the wire sorts it,
    /// stably by <see cref="EventsGrpcService.DisplayOrderKey"/>. The SDK's join has no ORDER BY, so options with the
    /// same display order keep the database's order there; here they are read by option id, the order MariaDB
    /// returns that join in. The template editor gives every option its own display order, so no tie occurs on a
    /// template.</para>
    /// </remarks>
    public async Task<IReadOnlyDictionary<int, ControlFieldFacts>> ReadAsync(IReadOnlyCollection<int> fieldIds,
        int languageId, bool withRules = true, CancellationToken ct = default)
    {
        if (fieldIds.Count == 0)
        {
            return NoFacts;
        }

        var ids = fieldIds.Distinct().ToList();
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var fields = await (from field in sdk.Fields.AsNoTracking()
                            join page in sdk.CheckLists on field.CheckListId equals page.Id
                            where ids.Contains(field.Id)
                            select new
                            {
                                field.Id,
                                Root = page.ParentId ?? page.Id,
                                Type = field.FieldType.Type,
                                field.Mandatory,
                                field.UnitName,
                                field.MinValue,
                                field.MaxValue,
                                field.DecimalCount,
                                Options = (from option in field.FieldOptions
                                           where withRules && option.WorkflowState != Removed
                                           from text in option.FieldOptionTranslations
                                           where text.LanguageId == languageId
                                           orderby option.Id, text.Id
                                           select new { option.Key, option.DisplayOrder })
                                    .ToList()
                            })
            .ToListAsync(ct).ConfigureAwait(false);
        if (fields.Count == 0)
        {
            return NoFacts;
        }

        var controlRoots = await ControlTemplateCheckLists.ReadAsync(dbContext, ct).ConfigureAwait(false);
        var controlFields = fields.Where(x => controlRoots.Contains(x.Root)).ToList();
        if (controlFields.Count == 0)
        {
            return NoFacts;
        }

        var rules = new List<(int FieldId, RuleSpec Rule)>();
        if (withRules)
        {
            var controlIds = controlFields.Select(x => x.Id).ToList();
            rules = (await dbContext.FieldRules.AsNoTracking()
                    .Where(x => controlIds.Contains(x.FieldId) && x.WorkflowState != Removed)
                    .OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id)
                    .Select(x => new { x.FieldId, x.Id, x.Condition, x.ConditionValue, x.Action, x.ActionValue })
                    .ToListAsync(ct).ConfigureAwait(false))
                .Select(x => (x.FieldId, new RuleSpec(x.Id, x.Condition, x.ConditionValue, x.Action, x.ActionValue)))
                .ToList();
        }

        var rulesByField = rules.ToLookup(x => x.FieldId, x => x.Rule);
        return controlFields.ToDictionary(x => x.Id, x => new ControlFieldFacts(
            x.Id, x.Type ?? string.Empty, x.Mandatory == 1, x.UnitName, x.MinValue, x.MaxValue, x.DecimalCount,
            rulesByField[x.Id].ToList(),
            x.Options.OrderBy(o => EventsGrpcService.DisplayOrderKey(o.DisplayOrder)).Select(o => o.Key).ToList()));
    }

    /// <remarks>
    /// Every row counts with its <c>Version</c>, which every create, update and soft delete moves (removed rows
    /// included), so the count and the version sum change on any save that writes one of them: one plugin query for
    /// the templates among the forms and their FieldRules, one SDK query for their fields, options and option
    /// texts, the latter only when a form is a template.
    /// </remarks>
    public async Task<IReadOnlyDictionary<int, string>> ReadRuleStampsAsync(IReadOnlyCollection<int> checkListIds,
        CancellationToken ct = default)
    {
        var roots = checkListIds.Where(x => x != 0).Distinct().ToList();
        if (roots.Count == 0)
        {
            return NoStamps;
        }

        var ruleStamps = (await dbContext.ControlTemplates.AsNoTracking()
                .Where(t => roots.Contains(t.CheckListId))
                .Select(t => new
                {
                    t.CheckListId,
                    Count = (from key in dbContext.ControlTemplateFields
                             where key.ControlTemplateId == t.Id
                             join rule in dbContext.FieldRules on key.FieldId equals rule.FieldId
                             select rule.Id).Count(),
                    Sum = (from key in dbContext.ControlTemplateFields
                           where key.ControlTemplateId == t.Id
                           join rule in dbContext.FieldRules on key.FieldId equals rule.FieldId
                           select (long)rule.Version).Sum()
                })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.CheckListId)
            .ToDictionary(g => g.Key, g => string.Join(",", g.OrderBy(x => x.Count).ThenBy(x => x.Sum)
                .Select(x => Stamp(x.Count, x.Sum))));
        if (ruleStamps.Count == 0)
        {
            return NoStamps;
        }

        var templateRoots = ruleStamps.Keys.ToList();
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var formStamps = (await sdk.CheckLists.AsNoTracking()
                .Where(c => templateRoots.Contains(c.Id))
                .Select(c => new
                {
                    c.Id,
                    Fields = sdk.Fields.Count(f => f.CheckListId == c.Id || f.CheckList.ParentId == c.Id),
                    FieldVersions = sdk.Fields.Where(f => f.CheckListId == c.Id || f.CheckList.ParentId == c.Id)
                        .Sum(f => (long)f.Version),
                    Options = sdk.FieldOptions.Count(o =>
                        o.Field.CheckListId == c.Id || o.Field.CheckList.ParentId == c.Id),
                    OptionVersions = sdk.FieldOptions
                        .Where(o => o.Field.CheckListId == c.Id || o.Field.CheckList.ParentId == c.Id)
                        .Sum(o => (long)o.Version),
                    Texts = sdk.FieldOptionTranslations.Count(t =>
                        t.FieldOption.Field.CheckListId == c.Id || t.FieldOption.Field.CheckList.ParentId == c.Id),
                    TextVersions = sdk.FieldOptionTranslations
                        .Where(t => t.FieldOption.Field.CheckListId == c.Id
                                    || t.FieldOption.Field.CheckList.ParentId == c.Id)
                        .Sum(t => (long)t.Version)
                })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id, x =>
                $"{Stamp(x.Fields, x.FieldVersions)};{Stamp(x.Options, x.OptionVersions)};{Stamp(x.Texts, x.TextVersions)}");

        return ruleStamps.ToDictionary(x => x.Key,
            x => $"{x.Value};{formStamps.GetValueOrDefault(x.Key, string.Empty)}");
    }

    public async Task<bool> IsControlFormAsync(int checkListId, CancellationToken ct = default) =>
        checkListId > 0 && await dbContext.ControlTemplates.AsNoTracking()
            .AnyAsync(x => x.CheckListId == checkListId, ct).ConfigureAwait(false);

    private static string Stamp(long count, long versionSum) =>
        string.Create(CultureInfo.InvariantCulture, $"{count}:{versionSum}");
}
