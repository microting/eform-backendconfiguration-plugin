using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// Compliance part 4 adds the tables <c>ControlRuleHits</c> and <c>ControlOfficeRegistrations</c> (and their
/// versions), and a tenant that has not switched the module on must never read or write one. The same mechanism as
/// part 3's <see cref="NewTableGuard"/>, as a second guard because that file is an existing test: this fixture has no
/// namespace, so NUnit runs it once around the whole assembly; it listens to every command Entity Framework sends
/// and records those that name a part 4 table, unless the test fixture that sent it is one of part 4's own (its own
/// class name, not a base class's, starts with <c>ComplianceStatus</c>, <c>OfficeRegistration</c> or
/// <c>ControlFollowUp</c>), so a <c>StatusBaseline</c> fixture, which records what a tenant with the switch off sees,
/// is never exempt. Schema DDL from migrations (CREATE or DROP TABLE, CREATE or DROP INDEX, ALTER TABLE without a SELECT,
/// and plain statements on <c>__EFMigrationsHistory</c> that name no part 4 table) is not tenant access; a command is
/// exempt only if EVERY statement in it is such DDL. Part 3's baseline fixtures (class name starting with
/// <c>ControlSetsBaseline</c>) snapshot every table of the model before and after a property delete to diff the rows;
/// those unfiltered whole-table reads (<c>SELECT ... FROM `T` AS `x`</c> and nothing after) are test harness, not
/// tenant access, and are exempt, while any other statement of those fixtures on a part 4 table is still reported.
/// At the end of the run it fails with the offending tests and statements.
/// </summary>
[SetUpFixture]
public sealed class PartFourTableGuard
{
    private const string CommandExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";

    private static readonly string[] PartFourPrefixes = ["ComplianceStatus", "OfficeRegistration", "ControlFollowUp"];

    private const string PartThreeBaselinePrefix = "ControlSetsBaseline";

    private static readonly Regex NewTable = new(
        @"(?<![A-Za-z0-9_])(ControlRuleHits|ControlRuleHitVersions"
        + "|ControlOfficeRegistrations|ControlOfficeRegistrationVersions)"
        + "(?![A-Za-z0-9_])", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SchemaDdl = new(
        @"^(CREATE\s+(UNIQUE\s+)?(TABLE|INDEX)|ALTER\s+TABLE|DROP\s+(TABLE|INDEX))(?![A-Za-z0-9_])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HistoryStatement = new(
        @"^(INSERT\s+INTO|DELETE\s+FROM|UPDATE)\s+`?__EFMigrationsHistory`?(?![A-Za-z0-9_])"
        + @"|^SELECT\b[^;]*?\bFROM\s+`?__EFMigrationsHistory`?(?![A-Za-z0-9_])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex SelectKeyword = new(
        @"\bSELECT\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LeadingNoise = new(
        @"^(\s+|--(?=\s|$)[^\n]*(\n|$)|#[^\n]*(\n|$)|/\*(?!!).*?\*/)+",
        RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex WholeTableSnapshot = new(
        @"^SELECT\s(?:(?!\bFROM\b)[^;])*\bFROM\s+`(ControlRuleHits|ControlRuleHitVersions"
        + @"|ControlOfficeRegistrations|ControlOfficeRegistrationVersions)`\s+AS\s+`[A-Za-z0-9_]+`\s*;?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly ConcurrentQueue<Offence> Found = new();
    private static IDisposable? _allListeners;

    /// <summary>One statement on a part 4 table, with the test that sent it.</summary>
    private sealed record Offence(string TestClass, string TestName, string Statement);

    [OneTimeSetUp]
    public void StartListening() =>
        _allListeners = DiagnosticListener.AllListeners.Subscribe(new ListenerObserver());

    [OneTimeTearDown]
    public void FailOnPartFourTableStatements()
    {
        _allListeners?.Dispose();
        var offences = Found.ToArray();
        Assert.That(offences, Is.Empty, "Statements on part 4 tables outside part 4's own fixtures:\n"
            + string.Join("\n", offences.Select(x => $"- {x.TestClass}.{x.TestName}: {x.Statement}")));
    }

    /// <summary>Whether a statement of the given test (the full name of its fixture) is one the guard reports. Internal so a test can pin the rules.</summary>
    internal static bool IsOffence(string commandText, string? testClass)
    {
        if (!NewTable.IsMatch(commandText)) return false;
        if (commandText.Split(';').All(IsSchemaStatement)) return false;
        testClass ??= "";
        var name = testClass[(testClass.LastIndexOf('.') + 1)..];
        if (name.StartsWith(PartThreeBaselinePrefix, StringComparison.Ordinal)
            && WholeTableSnapshot.IsMatch(StatementBody(commandText))) return false;
        return !PartFourPrefixes.Any(x => name.StartsWith(x, StringComparison.Ordinal));
    }

    /// <summary>A statement that is empty, migration-history bookkeeping, or schema DDL.</summary>
    private static bool IsSchemaStatement(string statement)
    {
        var body = StatementBody(statement);
        if (body.Length == 0) return true;
        if (HistoryStatement.IsMatch(body)) return !NewTable.IsMatch(body);
        return SchemaDdl.IsMatch(body) && !SelectKeyword.IsMatch(body);
    }

    /// <summary>A statement without its leading whitespace and comments, and without trailing whitespace.</summary>
    private static string StatementBody(string s) => LeadingNoise.Replace(s, "").TrimEnd();

    private static void Observe(string commandText)
    {
        var test = TestContext.CurrentContext.Test;
        if (IsOffence(commandText, test.ClassName))
        {
            Found.Enqueue(new Offence(test.ClassName ?? "(no test)", test.Name, commandText.ReplaceLineEndings(" ")));
        }
    }

    private sealed class ListenerObserver : IObserver<DiagnosticListener>
    {
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore") listener.Subscribe(new CommandObserver());
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }

    private sealed class CommandObserver : IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(KeyValuePair<string, object?> evt)
        {
            if (evt.Key == CommandExecuting && evt.Value is CommandEventData data)
            {
                Observe(data.Command.CommandText);
            }
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
}
