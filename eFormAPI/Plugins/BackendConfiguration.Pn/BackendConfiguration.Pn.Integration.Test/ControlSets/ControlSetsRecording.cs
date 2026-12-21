namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// Turns a returned object into readable JSON for the part 3 recordings. Like <c>Recorder</c> it walks the
/// code's own types, so a new, missing or renamed property changes the JSON. It differs in how it names ids: every
/// property called Id/...Id/...Ids/...Uid holds an id, and an id is written as its property's name and the order in
/// which that id was first seen ("PlanningId#2"), so a recording never depends on a database counter and needs no
/// table of kinds. 0 stays 0. Dates go through <see cref="StableNames"/>, so a date that no test named throws.
/// </summary>
internal sealed partial class ControlSetsRecorder(StableNames names, DateTime weekOneMonday)
{
    private readonly DateNamer _dates = new(names, weekOneMonday);
    private readonly Dictionary<(string Kind, long Id), string> _tokens = new();
    private readonly Dictionary<string, int> _counts = new();
    private DateTime? _start;

    public JsonNode? Json(object? value) => Json(value, "", value?.GetType().Name ?? "");

    private string Token(string kind, long id)
    {
        if (_tokens.TryGetValue((kind, id), out var token)) return token;
        _counts[kind] = _counts.GetValueOrDefault(kind) + 1;
        return _tokens[(kind, id)] = $"{kind}#{_counts[kind]}";
    }

    private static bool IsIdName(string property) => IdName().IsMatch(property);

    private JsonNode? Json(object? value, string owner, string property)
    {
        var where = $"{owner}.{property}";
        switch (value)
        {
            case null: return null;
            case string text: return Text(text, owner, property);
            case DateTime time: return Time(time, where);
            case DateTimeOffset time: return Time(time.UtcDateTime, where);
            case bool flag: return flag;
            case DayOfWeek weekday when _start is { } start: return DateNamer.Weekday((int)weekday, start);
            case Enum constant: return constant.ToString();
            case Guid guid: throw new InvalidOperationException($"{where}: GUID {guid} has no stable name");
            case int or long or short or uint or ulong or byte:
                var number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                if (property == "DayOfMonth" && number != 0)
                {
                    return DateNamer.DayOfMonth((int)number, _start
                        ?? throw new InvalidOperationException($"{where}: a day of the month needs a start date to name it"));
                }

                if (property == "DayOfWeek" && _start is { } weekdayStart)
                {
                    return DateNamer.Weekday((int)number, weekdayStart);
                }

                if (IsIdName(property))
                {
                    return number == 0 ? 0 : Token(property == "Id" ? owner : property, number);
                }

                return number is < 20000 and > -20000
                    ? number
                    : throw new InvalidOperationException($"{where}: {number} looks like an id");
            case double or float or decimal:
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            case TimeSpan span: return span.ToString("c", CultureInfo.InvariantCulture);
            case IDictionary map:
                var entries = new SortedDictionary<string, JsonNode?>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in map)
                {
                    var key = entry.Key is int or long
                        ? Token(property + "Key", Convert.ToInt64(entry.Key, CultureInfo.InvariantCulture))
                        : ColumnKeyName(entry.Key.ToString()!) ?? entry.Key.ToString()!;
                    entries.Add(key, Json(entry.Value, property, "Value"));
                }

                return new JsonObject(entries);
            case IEnumerable list when property == "UpcomingOccurrenceDates":
                return DateNamer.Upcoming(list.Cast<string>().Select(x =>
                    DateTime.ParseExact(x, "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList(), _start);
            case IEnumerable list:
                // The elements of AssigneeIds are ids of the kind the list is named after.
                return new JsonArray(list.Cast<object?>().Select(x => Json(x, owner, property)).ToArray());
        }

        var type = value.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
        {
            var key = type.GetProperty("Key")!.GetValue(value);
            return new JsonObject
            {
                ["Key"] = key is int or long
                    ? Token(property + "Key", Convert.ToInt64(key, CultureInfo.InvariantCulture))
                    : Json(key, property, "Key"),
                ["Value"] = Json(type.GetProperty("Value")!.GetValue(value), property, "Value")
            };
        }

        var json = new JsonObject { ["$type"] = type.Name };
        var outer = _start;
        _start = StartOf(value) ?? outer;
        foreach (var member in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(x => x.GetIndexParameters().Length == 0).OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            json[member.Name] = Json(member.GetValue(value), type.Name, member.Name);
        }

        _start = outer;
        return json;
    }

    private JsonNode Text(string text, string owner, string property)
    {
        if (Guid.TryParse(text, out _))
        {
            throw new InvalidOperationException($"{owner}.{property}: GUID {text} has no stable name");
        }

        if (text.Length > 0 && text.All(char.IsDigit) && IsIdName(property))
        {
            return Token(property == "Id" ? owner : property, long.Parse(text, CultureInfo.InvariantCulture));
        }

        if (ColumnKeyName(text) is { } columnKey) return columnKey;

        // Report column keys carry the field's id ("field_12").
        text = FieldKey().Replace(text, m => "field_" + Token("field", long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)));
        return DateText().Replace(text, match =>
        {
            var parsed = DateTime.TryParseExact(match.Value, ["dd.MM.yyyy", "MM/dd/yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? day
                : DateTime.Parse(match.Value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            return Time(parsed, $"{owner}.{property}");
        });
    }

    /// <summary>
    /// The compliance report names its answer columns "f" and the field's id ("f55056"), as column keys and as the
    /// keys of a row's cells; the id is a database counter, so it is written by first-seen order ("f:field#1").
    /// </summary>
    private string? ColumnKeyName(string text)
    {
        var match = ColumnKey().Match(text);
        return match.Success
            ? "f:" + Token("field", long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>A date, as <see cref="DateNamer"/> writes it, relative to the start of the object being written.</summary>
    private string Time(DateTime value, string where) => _dates.Date(value, _start, where);

    /// <summary>The start of the object being written: its StartDate, or else its TaskDate (the day of its tile).</summary>
    private static DateTime? StartOf(object value)
    {
        var type = value.GetType();
        var start = type.GetProperty("StartDate")?.GetValue(value);
        if (start is DateTime date) return date;
        if (type.GetProperty("TaskDate")?.GetValue(value) is string day
            && DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    [GeneratedRegex("(Id|Ids|Uid|UId|Uuid|ID)$")]
    private static partial Regex IdName();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}([T ]\d{2}:\d{2}(:\d{2}(\.\d+)?)?Z?)?|\b\d{2}\.\d{2}\.\d{4}\b|\b\d{2}/\d{2}/\d{4}\b")]
    private static partial Regex DateText();

    [GeneratedRegex(@"^f(\d+)$")]
    private static partial Regex ColumnKey();

    [GeneratedRegex(@"field_(\d+)")]
    private static partial Regex FieldKey();
}

/// <summary>
/// The recording files of part 3: <c>TestData/&lt;folder&gt;/&lt;name&gt;.json</c> next to the test project. A test
/// compares with its file and fails when the file is missing. Only a run with FIELD_FREQUENCY_REWRITE_RECORDINGS=1
/// writes the files (and passes); review the diff, then run again without it.
/// </summary>
internal static class ControlSetsRecording
{
    public const string RewriteVariable = "FIELD_FREQUENCY_REWRITE_RECORDINGS";

    public static async Task AssertAsync(
        JsonNode? actual, string folder, string name, [CallerFilePath] string testFile = "")
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n"
        };
        await AssertTextAsync((actual?.ToJsonString(options) ?? "null") + "\n", folder, name, testFile);
    }

    /// <summary>
    /// As <see cref="AssertAsync(JsonNode?, string, string, string)"/>, but <paramref name="normalise"/> runs on a copy
    /// of the result and on the recording before they are compared: for values that depend on the day the test runs.
    /// A rewrite still writes the result as it is.
    /// </summary>
    public static async Task AssertAsync(JsonNode? actual, string folder, string name, Action<JsonNode> normalise,
        [CallerFilePath] string testFile = "")
    {
        var path = RecordingPath(folder, name, testFile);
        if (Environment.GetEnvironmentVariable(RewriteVariable) == "1" || actual is null || !File.Exists(path))
        {
            await AssertAsync(actual, folder, name, testFile);
            return;
        }

        var expected = JsonNode.Parse(await File.ReadAllTextAsync(path));
        Assert.That(expected, Is.Not.Null, $"{folder}/{name} is an empty recording.");
        var result = actual.DeepClone();
        normalise(result);
        normalise(expected!);
        var options = new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n"
        };
        Assert.That(result.ToJsonString(options).Split('\n'), Is.EqualTo(expected!.ToJsonString(options).Split('\n')),
            $"{folder}/{name} no longer matches its recording. Full result:\n{actual.ToJsonString(options)}");
    }

    private static string RecordingPath(string folder, string name, string testFile)
    {
        // The test project's root: this file lives in <root>/ControlSets/.
        return Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(testFile))!, "TestData", folder,
            $"{name}.json");
    }

    public static async Task AssertTextAsync(
        string text, string folder, string name, [CallerFilePath] string testFile = "")
    {
        var path = RecordingPath(folder, name, testFile);
        if (Environment.GetEnvironmentVariable(RewriteVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text);
            return;
        }

        Assert.That(File.Exists(path), Is.True,
            $"{folder}/{name} has no recording. Record it with {RewriteVariable}=1, review the file and stage it.");

        var expected = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        Assert.That(text.Split('\n'), Is.EqualTo(expected.Split('\n')),
            $"{folder}/{name} no longer matches its recording. Full result:\n{text}");
    }
}

/// <summary>
/// Names a date that no test could name, in a way that is the same whatever day the test runs: the whole months from
/// an anchor date (year*12+month arithmetic, never AddMonths, which clamps), then the day of the month against the
/// anchor's. "same day" when the day numbers match; "last day" when the date is the last day of a month too short for
/// the anchor's day number (the clamp); otherwise "+Nd" or "-Nd" from the same day number. A time of day is appended.
/// </summary>
internal static class OutsideDateLabel
{
    public static string For(DateTime value, DateTime anchor, string anchorName)
    {
        var months = (value.Year - anchor.Year) * 12 + value.Month - anchor.Month;
        var length = DateTime.DaysInMonth(value.Year, value.Month);
        var day = value.Day == anchor.Day ? "same day"
            : value.Day == length && anchor.Day > length ? "last day"
            : value.Day > anchor.Day ? $"+{value.Day - anchor.Day}d"
            : $"-{anchor.Day - value.Day}d";
        var clock = value.TimeOfDay == TimeSpan.Zero
            ? ""
            : " " + value.ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture);
        return $"{anchorName} {(months >= 0 ? "+" : "-")}{Math.Abs(months)}m {day}{clock}";
    }
}

/// <summary>
/// Writes everything a recording shows that comes from a date so that it is the same whatever day the test runs.
/// A day in weeks 1-4 of the tenant has its name ("Tue w1"); a moment of the run is &lt;now&gt;; any other date is the
/// word "start" when it is the start of the item, otherwise <see cref="OutsideDateLabel"/> from that start (from
/// Monday of week 1 when the item has none). A day or weekday number is written as its relation to the start
/// ("start day +2"), and the list of upcoming dates as its first day against the start's day number, then the gap
/// from each date to the next ("+1m same day"): how far the first one lies from the start depends on today.
/// </summary>
internal sealed class DateNamer(StableNames names, DateTime weekOneMonday)
{
    public string Date(DateTime value, DateTime? start, string where)
    {
        try
        {
            return names.Time(value, where);
        }
        catch (InvalidOperationException)
        {
            if (start is not { } anchor) return OutsideDateLabel.For(value, weekOneMonday, "Mon w1");
            return value.Date == anchor.Date && value.TimeOfDay == TimeSpan.Zero
                ? "start"
                : OutsideDateLabel.For(value, anchor, "start");
        }
    }

    public static string DayOfMonth(int value, DateTime start) =>
        value == start.Day ? "start day" : value > start.Day ? $"start day +{value - start.Day}" : $"start day -{start.Day - value}";

    public static string Weekday(int value, DateTime start)
    {
        var shift = ((value - (int)start.DayOfWeek) % 7 + 7) % 7;
        return shift == 0 ? "start weekday" : $"start weekday +{shift}";
    }

    public static JsonArray Upcoming(IReadOnlyList<DateTime> dates, DateTime? start)
    {
        var json = new JsonArray();
        for (var i = 0; i < dates.Count; i++)
        {
            json.Add(i == 0
                ? "first: " + DayOfMonth(dates[0].Day,
                    start ?? throw new InvalidOperationException("a list of upcoming dates needs a start date"))
                : OutsideDateLabel.For(dates[i], dates[i - 1], "").TrimStart());
        }

        return json;
    }
}
