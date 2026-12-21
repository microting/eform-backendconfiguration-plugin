namespace BackendConfiguration.Pn.Integration.Test;

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;

/// <summary>
/// The names a test gives to what differs between two runs: database ids, dates and the time of
/// the run. Anything that is not named throws, so a recording never hides a value silently.
/// </summary>
internal sealed partial class StableNames
{
    private readonly Dictionary<(string Kind, long Id), string> _ids = new();
    private readonly Dictionary<DateTime, string> _days = new();
    private readonly DateTime _runStart = DateTime.UtcNow.AddSeconds(-2);

    public void Id(string kind, long id, string name)
    {
        if (_ids.TryAdd((kind, id), $"{kind}:{name}") || _ids[(kind, id)] == $"{kind}:{name}") return;
        throw new InvalidOperationException($"{kind} id {id} is both {_ids[(kind, id)]} and {name}");
    }

    public void Day(DateTime day, string name) => _days[day.Date] = name;

    /// <summary>The name of an id. Null and 0 (= "none" everywhere in this code base) stay as they are.</summary>
    public JsonNode IdName(string kind, long id, string where) =>
        id == 0
            ? JsonValue.Create(0)
            : _ids.TryGetValue((kind, id), out var name)
                ? JsonValue.Create(name)
                : throw new InvalidOperationException($"{where}: {kind} id {id} has no stable name");

    /// <summary>A named day, with the time of day when there is one; or &lt;now&gt; for a moment in this run.</summary>
    public string Time(DateTime value, string where)
    {
        if (value >= _runStart && value <= DateTime.UtcNow.AddSeconds(2)) return "<now>";
        if (value == default) return "<no time>";
        if (!_days.TryGetValue(value.Date, out var name))
        {
            throw new InvalidOperationException($"{where}: the time {value:O} has no stable name");
        }

        return value.TimeOfDay == TimeSpan.Zero
            ? name
            : $"{name} {value.ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// Replaces every date written inside a text: ISO with or without time, dd.MM.yyyy, or MM/dd/yyyy (the
    /// culture the tests run in).
    /// </summary>
    public string Text(string value, string where) =>
        DateText().Replace(value, match =>
        {
            var parsed = DateTime.TryParseExact(match.Value, ["dd.MM.yyyy", "MM/dd/yyyy"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? day
                : DateTime.Parse(match.Value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            return Time(parsed, where);
        });

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}([T ]\d{2}:\d{2}(:\d{2}(\.\d+)?)?Z?)?|\b\d{2}\.\d{2}\.\d{4}\b|\b\d{2}/\d{2}/\d{4}\b")]
    private static partial Regex DateText();
}

/// <summary>
/// Turns a whole returned object into readable JSON and compares it with the file in Recordings/.
/// It walks the code's own types, so a new, missing or renamed property changes the JSON. To
/// record again after an intended change run with FIELD_FREQUENCY_REWRITE_RECORDINGS=1 and review
/// the diff; a rewriting run fails on purpose, so it can never pass as a check.
/// </summary>
internal sealed class Recorder(StableNames names)
{
    /// <summary>Which kind of id a property holds. A property that ends in Id(s)/Uid and is not here throws.</summary>
    private static readonly Dictionary<string, string> IdKinds = new()
    {
        ["PropertyId"] = "property", ["BoardId"] = "board", ["AreaId"] = "area",
        ["AssigneeIds"] = "site", ["WorkerSiteIds"] = "site", ["SiteId"] = "site",
        ["CompletedBySiteId"] = "site", ["AssignedSiteId"] = "site",
        ["PlanningId"] = "planning", ["ItemId"] = "planning",
        ["AreaRulePlanningId"] = "task", ["CalendarTaskResponseModel.Id"] = "task", ["Event.Id"] = "task",
        ["ComplianceId"] = "round", ["Compliance.Id"] = "round",
        ["ExceptionId"] = "exception", ["CalendarOccurrenceException.Id"] = "exception",
        ["SdkCaseId"] = "case", ["MicrotingSdkCaseId"] = "case", ["CaseId"] = "case",
        ["Case.Id"] = "case", ["MicrotingUid"] = "cloudCase", ["MicrotingUId"] = "cloudCase",
        ["SiteMicrotingUuid"] = "cloudSite",
        ["EformId"] = "form", ["eFormId"] = "form", ["CheckListId"] = "form",
        ["MicrotingSdkeFormId"] = "form", ["TemplateId"] = "form", ["CheckListValue.Id"] = "form",
        ["ReplyElement.Id"] = "form",
        ["ReportEformItemModel.Id"] = "planningCase",
        // Named PlanningCaseSiteId, but the deploy stores the PlanningCase id in it (known to the product code).
        ["Compliance.PlanningCaseSiteId"] = "planningCase",
        ["FieldId"] = "field", ["FormField.Id"] = "field", ["Field.Id"] = "field",
        ["FormField.EntityGroupId"] = "entityGroup",
        ["ItemHeaders.Key"] = "field", ["FieldValue.Id"] = "answer",
        ["ItemPlanningTagId"] = "tag", ["HeadlineTagId"] = "tag",
        ["CommonTranslationsModel.Id"] = "translation", ["LanguageId"] = "language",
        ["CreatedByUserId"] = "user", ["UpdatedByUserId"] = "user",
        ["DoneById"] = "worker", ["WorkerId"] = "worker", ["UnitId"] = "unit", ["CheckListSiteId"] = "formSite",
        // Named WorkerId, but it holds the SDK site id.
        ["CalendarToggleCompleteResult.WorkerId"] = "site",
        ["DoneByUserId"] = "worker"
    };

    /// <summary>Properties that hold an id inside a text, e.g. "field_12".</summary>
    private static readonly Dictionary<string, string> TextsWithAnId = new()
    {
        ["ComplianceReportColumnModel.Key"] = "field", ["Cells.Key"] = "field"
    };

    public static async Task AssertMatchesAsync(
        JsonNode? actual, string recordingName, [CallerFilePath] string testFile = "")
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n"
        };
        var text = (actual?.ToJsonString(options) ?? "null") + "\n";
        var path = Path.Combine(Path.GetDirectoryName(testFile)!, "Recordings", $"{recordingName}.json");

        if (Environment.GetEnvironmentVariable("FIELD_FREQUENCY_REWRITE_RECORDINGS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text);
            Assert.Fail($"Rewrote {path}. Review the diff and run again without the variable.");
        }

        var expected = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        Assert.That(text.Split('\n'), Is.EqualTo(expected.Split('\n')),
            $"{recordingName} no longer matches its recording. Full result:\n{text}");
    }

    public JsonNode? Json(object? value) => Json(value, "", value?.GetType().Name ?? "");

    private JsonNode? Json(object? value, string owner, string property)
    {
        var where = $"{owner}.{property}";
        switch (value)
        {
            case null: return null;
            case IMessage message: return Message(message);
            case string text: return Text(text, owner, property);
            case DateTime time: return names.Time(time, where);
            case bool flag: return flag;
            case System.Enum constant: return constant.ToString();
            case Guid guid: throw new InvalidOperationException($"{where}: GUID {guid} has no stable name");
            case int or long or short or uint or ulong:
                var number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                if (KindOf(owner, property) is { } kind) return names.IdName(kind, number, where);
                // FieldFrequencyTestBase starts the tenant's ids here, so this is an id under another name.
                return number < 20000 ? number : throw new InvalidOperationException($"{where}: {number} is an id");
            case double or float or decimal:
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            case Stream stream: return FileContent(stream);
            case XmlNode node: return Text(node.OuterXml, owner, property);
            case IDictionary map:
                var entries = new SortedDictionary<string, JsonNode?>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in map)
                {
                    entries.Add(Json(entry.Key, property, "Key")!.ToString(), Json(entry.Value, property, "Value"));
                }

                return new JsonObject(entries);
            case IEnumerable list:
                // The elements of AssigneeIds are ids of the kind the list is named after.
                return new JsonArray(list.Cast<object?>().Select(x => Json(x, owner, property)).ToArray());
        }

        var type = value.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
        {
            return new JsonObject
            {
                ["Key"] = Json(type.GetProperty("Key")!.GetValue(value), property, "Key"),
                ["Value"] = Json(type.GetProperty("Value")!.GetValue(value), property, "Value")
            };
        }

        var json = new JsonObject { ["$type"] = type.Name };
        foreach (var member in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(x => x.GetIndexParameters().Length == 0).OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            json[member.Name] = Json(member.GetValue(value), type.Name, member.Name);
        }

        return json;
    }

    /// <summary>One stored row: every column the database model maps, without the linked rows.</summary>
    public JsonNode Row(Microsoft.EntityFrameworkCore.DbContext context, object entity)
    {
        var json = new JsonObject { ["$row"] = entity.GetType().Name };
        foreach (var column in context.Entry(entity).Properties.OrderBy(x => x.Metadata.Name, StringComparer.Ordinal))
        {
            json[column.Metadata.Name] = Json(column.CurrentValue, entity.GetType().Name, column.Metadata.Name);
        }

        return json;
    }

    private JsonNode? Message(IMessage message)
    {
        if (message is Timestamp timestamp) return names.Time(timestamp.ToDateTime(), "Timestamp");
        var type = message.Descriptor.Name;
        var json = new JsonObject { ["$type"] = type };
        foreach (var field in message.Descriptor.Fields.InDeclarationOrder())
        {
            // The C# name, so ids in messages and in models share one table of kinds.
            var property = string.Concat(field.Name.Split('_').Select(x => char.ToUpperInvariant(x[0]) + x[1..]));
            var value = field.HasPresence && !field.Accessor.HasValue(message)
                ? null
                : field.Accessor.GetValue(message);
            json[field.Name] = (type, field.Name) switch
            {
                ("Event", "version") when value is long micros =>
                    names.Time(DateTime.UnixEpoch.AddMicroseconds(micros), "Event.version"),
                ("Event", "etag") => value is "" ? "" : "<etag>",
                _ when value is string text && text.Length > 0 && KindOf(type, property) is { } kind =>
                    names.IdName(kind, long.Parse(text, CultureInfo.InvariantCulture), $"{type}.{field.Name}"),
                _ => Json(value, type, property)
            };
        }

        return json;
    }

    private JsonNode Text(string text, string owner, string property)
    {
        if (Guid.TryParse(text, out _))
        {
            throw new InvalidOperationException($"{owner}.{property}: GUID {text} has no stable name");
        }

        // OriginalId is the number an element has in the form's XML, not an id of a stored row: it stays as it is.
        if (property is not "OriginalId" && text.Length > 0 && text.All(char.IsDigit)
            && KindOf(owner, property) is { } idKind)
        {
            return names.IdName(idKind, long.Parse(text, CultureInfo.InvariantCulture), $"{owner}.{property}");
        }

        if (TextsWithAnId.TryGetValue($"{owner}.{property}", out var kind))
        {
            return Regex.Replace(text, @"\d+", digits => names.IdName(
                kind, long.Parse(digits.Value, CultureInfo.InvariantCulture), $"{owner}.{property}").ToString());
        }

        return names.Text(text, $"{owner}.{property}");
    }

    private JsonNode FileContent(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        // A byte order mark and \r stay visible: they are part of the file the user gets.
        var text = new UTF8Encoding(false, true).GetString(copy.ToArray()).Replace("\uFEFF", "<BOM>");
        var lines = names.Text(text, "file").Split('\n');
        return new JsonArray(lines.Select(x => (JsonNode?)NameIdColumns(lines[0], x)).ToArray());
    }

    /// <summary>Names the ids in a CSV's id columns. They stand before any column with free text.</summary>
    private string NameIdColumns(string header, string line)
    {
        if (line == header || line.Length == 0) return line;
        var columns = header.TrimEnd('\r').Split(';');
        var cells = line.Split(';');
        for (var i = 0; i < columns.Length; i++)
        {
            if (KindOf("file", columns[i].Replace("<BOM>", "")) is { } kind && cells[i].Length > 0)
            {
                cells[i] = names.IdName(kind, long.Parse(cells[i], CultureInfo.InvariantCulture), columns[i])
                    .ToString();
            }
        }

        return string.Join(';', cells);
    }

    private static string? KindOf(string owner, string property)
    {
        if (IdKinds.TryGetValue($"{owner}.{property}", out var kind) || IdKinds.TryGetValue(property, out kind))
        {
            return kind;
        }

        return Regex.IsMatch(property, "(Id|Ids|Uid|UId|Uuid|ID)$")
            ? throw new InvalidOperationException($"{owner}.{property} looks like an id, but its kind is not known")
            : null;
    }
}
