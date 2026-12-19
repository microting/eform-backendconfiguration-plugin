namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;

/// <summary>
/// Every row one wizard create writes (and, for the SDK, the one column it changes), as JSON. Ids are replaced by
/// the name of the table they belong to and the order they appear in ("AreaRule#1"), so the text depends on neither
/// the database counters nor the order the tests ran in. A moment of the run is written as &lt;now&gt;; any other
/// date stays as the test gave it. The rows are those of one property (the plugin tables), the plannings that carry
/// the property's tag (items planning), and the task's form (SDK).
/// </summary>
internal static class WizardRowSnapshot
{
    public static async Task<string> TakeAsync(
        BackendConfigurationPnDbContext pn, ItemsPlanningPnDbContext ip, MicrotingDbContext sdk, int propertyId)
    {
        var writer = new RowWriter();
        var tables = new JsonObject();

        // Plugin database.
        var rules = await pn.AreaRules.AsNoTracking().Where(x => x.PropertyId == propertyId)
            .Select(x => x.Id).ToListAsync();
        var plannings = await pn.AreaRulePlannings.AsNoTracking().Where(x => x.PropertyId == propertyId)
            .Select(x => x.Id).ToListAsync();
        await Add("AreaRules", pn, pn.AreaRules.Where(x => x.PropertyId == propertyId));
        await Add("AreaRuleVersions", pn, pn.AreaRuleVersions.Where(x => rules.Contains(x.AreaRuleId)));
        await Add("AreaRuleTranslations", pn, pn.AreaRuleTranslations.Where(x => rules.Contains(x.AreaRuleId)));
        await Add("AreaRulePlannings", pn, pn.AreaRulePlannings.Where(x => x.PropertyId == propertyId));
        await Add("AreaRulePlanningVersions", pn,
            pn.AreaRulesPlanningVersions.Where(x => plannings.Contains(x.AreaRulePlanningId)));
        await Add("PlanningSites (plugin)", pn, pn.PlanningSites.Where(x => plannings.Contains(x.AreaRulePlanningsId)));
        await Add("AreaRulePlanningTags", pn,
            pn.AreaRulePlanningTags.Where(x => plannings.Contains(x.AreaRulePlanningId)));
        await Add("AreaRulePlanningWorkerTags", pn,
            pn.AreaRulePlanningWorkerTags.Where(x => plannings.Contains(x.AreaRulePlanningId)));

        // Items planning database: the plannings tagged with the property's tag.
        var propertyTag = await pn.Properties.AsNoTracking().Where(x => x.Id == propertyId)
            .Select(x => x.ItemPlanningTagId).SingleAsync();
        var planningIds = await ip.PlanningsTags.AsNoTracking().Where(x => x.PlanningTagId == propertyTag)
            .Select(x => x.PlanningId).Distinct().ToListAsync();
        await Add("Plannings", ip, ip.Plannings.Where(x => planningIds.Contains(x.Id)));
        await Add("PlanningVersions", ip, ip.PlanningVersions.Where(x => planningIds.Contains(x.PlanningId)));
        await Add("PlanningSites (items planning)", ip, ip.PlanningSites.Where(x => planningIds.Contains(x.PlanningId)));
        await Add("PlanningsTags", ip, ip.PlanningsTags.Where(x => planningIds.Contains(x.PlanningId)));
        await Add("PlanningNameTranslations", ip,
            ip.PlanningNameTranslation.Where(x => planningIds.Contains(x.PlanningId)));

        // SDK: the create switches IsDoneAtEditable on for the form it plans.
        var formIds = await pn.AreaRules.AsNoTracking().Where(x => x.PropertyId == propertyId && x.EformId != null)
            .Select(x => x.EformId!.Value).Distinct().ToListAsync();
        var forms = new JsonArray();
        foreach (var form in await sdk.CheckLists.AsNoTracking().Where(x => formIds.Contains(x.Id))
                     .OrderBy(x => x.Id).ToListAsync())
        {
            forms.Add(new JsonObject
            {
                ["Id"] = writer.Token("CheckList", form.Id), ["IsDoneAtEditable"] = form.IsDoneAtEditable,
                ["Version"] = form.Version
            });
        }

        tables["SDK CheckLists"] = forms;
        return tables.ToJsonString(RowWriter.Options) + "\n";

        async Task Add<T>(string table, DbContext context, IQueryable<T> query) where T : class
        {
            var rows = new JsonArray();
            foreach (var entity in await query.AsNoTracking().OrderBy(x => EF.Property<int>(x, "Id")).ToListAsync())
            {
                rows.Add(writer.Row(context, entity));
            }

            tables[table] = rows;
        }
    }
}

/// <summary>
/// One stored row as JSON: every column the model maps, in name order. Ids are written as the table they belong to
/// and the order they were first seen in ("AreaRule#1"); a moment of the run is &lt;now&gt;.
/// </summary>
internal sealed partial class RowWriter(bool raw = false, DateNamer? dates = null)
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n"
    };

    /// <summary>Foreign keys that EF does not know, by the table their value points at.</summary>
    private static readonly Dictionary<string, string> Kinds = new()
    {
        ["ItemPlanningId"] = "Planning", ["PlanningId"] = "Planning", ["PropertyId"] = "Property",
        ["EformId"] = "Form", ["RelatedEFormId"] = "Form", ["FolderId"] = "Folder", ["SdkFolderId"] = "Folder",
        ["ItemPlanningTagId"] = "PlanningTag", ["PlanningTagId"] = "PlanningTag",
        ["ReportGroupPlanningTagId"] = "PlanningTag", ["LanguageId"] = "Language", ["AreaId"] = "Area",
        ["SiteId"] = "Site", ["AreaRuleId"] = "AreaRule", ["AreaRulePlanningsId"] = "AreaRulePlanning", ["AreaRulePlanningId"] = "AreaRulePlanning"
    };

    /// <summary>The user id of the test tenant: a plain 1, not a row.</summary>
    private static readonly string[] UserColumns = ["CreatedByUserId", "UpdatedByUserId"];

    private readonly Dictionary<(string, long), string> _tokens = new();
    private readonly Dictionary<string, int> _counts = new();

    /// <summary>
    /// A writer made with <c>raw: true</c> writes an id as "§Table§12" instead of a token, so rows read at different
    /// times can be compared whatever else is in the database; <see cref="Tokenise"/> then names the ids of what is
    /// left, by the order they appear in it.
    /// </summary>
    public string Token(string kind, long id)
    {
        if (raw) return $"§{kind}§{id}";
        if (_tokens.TryGetValue((kind, id), out var token)) return token;
        _counts[kind] = _counts.GetValueOrDefault(kind) + 1;
        return _tokens[(kind, id)] = $"{kind}#{_counts[kind]}";
    }

    public JsonNode? Tokenise(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(x => KeyValuePair.Create(x.Key, Tokenise(x.Value)))),
        JsonArray a => new JsonArray(a.Select(Tokenise).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var text) && RawId().Match(text) is { Success: true } m =>
            Token(m.Groups[1].Value, long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)),
        _ => node?.DeepClone()
    };

    [GeneratedRegex("^§(.+)§(\\d+)$")]
    private static partial Regex RawId();

    public JsonObject Row(DbContext context, object entity)
    {
        var entry = context.Entry(entity);
        var entityName = entry.Metadata.ShortName();
        var row = new JsonObject();
        var start = entry.Metadata.FindProperty("StartDate") is { } startColumn
            && entry.Property(startColumn.Name).CurrentValue is DateTime startDate ? startDate : (DateTime?)null;
        foreach (var column in entry.Properties.OrderBy(x => x.Metadata.Name, StringComparer.Ordinal))
        {
            var name = column.Metadata.Name;
            var kind = column.Metadata.IsPrimaryKey()
                ? entityName
                : column.Metadata.GetContainingForeignKeys().FirstOrDefault()?.PrincipalEntityType.ShortName();
            row[name] = Value(column.CurrentValue, name, kind, start);
        }

        return row;
    }

    private JsonNode? Value(object? value, string column, string? kind, DateTime? start)
    {
        switch (value)
        {
            case null: return null;
            case DateTime time:
                if (Math.Abs((time - DateTime.UtcNow).TotalHours) < 1) return "<now>";
                return dates == null ? time.ToString("O", CultureInfo.InvariantCulture) : dates.Date(time, start, column);
            case DayOfWeek weekday when dates != null && start is { } anchor:
                return DateNamer.Weekday((int)weekday, anchor);
            case int dow when dates != null && start is { } anchor && column == "DayOfWeek":
                return DateNamer.Weekday(dow, anchor);
            case int dom when dates != null && column == "DayOfMonth" && dom != 0:
                return DateNamer.DayOfMonth(dom, start
                    ?? throw new InvalidOperationException("a day of the month needs a start date to name it"));
            case bool flag: return flag;
            case Enum constant: return constant.ToString();
            case string text: return text;
            case int or long when UserColumns.Contains(column):
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            case int or long:
                var number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                kind ??= Kinds.GetValueOrDefault(column);
                if (kind == null && column.EndsWith("Uid", StringComparison.Ordinal)) kind = column;
                if (kind == null && column.EndsWith("Id", StringComparison.Ordinal)) kind = column[..^2];

                return kind == null || number == 0 ? number : Token(kind, number);
            case double or float or decimal: return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            default: return value.ToString();
        }
    }
}
