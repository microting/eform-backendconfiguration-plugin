#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// Database rows as JSON that is the same on every run: each row's scalar columns by name, every date and time left
/// out, and every id (a column named Id, ...Id, ...Uid or ...Uuid) written as its kind and the order in which it was
/// first seen ("AreaRule#1"), so no database counter shows. The kind of "Id" is the row's type; of "AreaRuleId" it is
/// "AreaRule", so a reference and the row it points at carry the same name. One dump names the ids of one recording.
/// </summary>
internal sealed partial class RowDump
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["AreaRulePlannings"] = "AreaRulePlanning", ["AreaRulesPlanning"] = "AreaRulePlanning",
        ["Eform"] = "CheckList", ["ItemPlanning"] = "Planning", ["MicrotingSdkSite"] = "Site",
        ["MicrotingSdkCase"] = "Case", ["MicrotingSdkeForm"] = "CheckList"
    };

    private readonly Dictionary<(string Kind, long Id), string> _tokens = new();
    private readonly Dictionary<string, int> _counts = new();

    public JsonArray Rows<T>(IEnumerable<T> rows) where T : notnull =>
        new(rows.Select(x => (JsonNode?)Row(x)).ToArray());

    public JsonObject Row(object row)
    {
        var type = row.GetType();
        var json = new JsonObject();
        foreach (var member in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(x => x.GetIndexParameters().Length == 0 && IsScalar(x.PropertyType))
                     .OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            json[member.Name] = Value(member.GetValue(row), type.Name, member.Name);
        }

        return json;
    }

    private static bool IsScalar(Type type)
    {
        var inner = Nullable.GetUnderlyingType(type) ?? type;
        if (inner == typeof(DateTime) || inner == typeof(DateTimeOffset)) return false;
        return inner.IsPrimitive || inner.IsEnum || inner == typeof(string) || inner == typeof(decimal)
               || inner == typeof(Guid) || inner == typeof(TimeSpan);
    }

    private JsonNode? Value(object? value, string table, string column)
    {
        switch (value)
        {
            case null: return null;
            case bool flag: return flag;
            case Enum constant: return constant.ToString();
            case Guid: return "<guid>";
            case TimeSpan span: return span.ToString("c", CultureInfo.InvariantCulture);
            case string text when Guid.TryParse(text, out _): return "<guid>";
            case string text when IsIdName(column) && text.Length > 0 && text.All(char.IsDigit):
                return Token(KindOf(table, column), long.Parse(text, CultureInfo.InvariantCulture));
            case string text: return text;
            case double or float or decimal: return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }

        var number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        return IsIdName(column) && number != 0 ? Token(KindOf(table, column), number) : number;
    }

    private static string KindOf(string table, string column)
    {
        if (column == "Id") return table;
        var kind = column.EndsWith("Id", StringComparison.Ordinal) ? column[..^2] : column;
        return Aliases.GetValueOrDefault(kind, kind);
    }

    private string Token(string kind, long id)
    {
        if (_tokens.TryGetValue((kind, id), out var token)) return token;
        _counts[kind] = _counts.GetValueOrDefault(kind) + 1;
        return _tokens[(kind, id)] = $"{kind}#{_counts[kind]}";
    }

    private static bool IsIdName(string column)
    {
        return IdName().IsMatch(column);
    }

    [GeneratedRegex("(Id|Ids|Uid|UId|Uuid|ID)$")]
    private static partial Regex IdName();
}
