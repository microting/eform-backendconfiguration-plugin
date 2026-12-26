using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// Compliance part 8 (Medarbejdere, R9) writes the worker's profile to WorkerProfiles and its groups' settings to
/// WorkerGroupSettings (with their Versions tables), and a tenant that has not switched the module on must never read
/// or write one (no-change rule). Same mechanism as <see cref="PartFiveTableGuard"/>, which is not edited: a
/// namespace-less fixture that records every statement naming one of those tables unless the test that sent it
/// belongs to <see cref="PartEightNamespace"/>; schema DDL from migrations is exempt, and so is the whole-table
/// snapshot read (SELECT of every column, nothing more) the part 3 baseline fixtures take of every table.
/// WorkerRoles is not guarded: it is reference data (six roles the base migration seeds), the same for every tenant.
/// </summary>
[SetUpFixture]
public sealed class PartEightTableGuard
{
    private const string CommandExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";

    /// <summary>The namespace every part 8 fixture lives in.</summary>
    public const string PartEightNamespace = "BackendConfiguration.Pn.Integration.Test.ComplianceWorkers";

    private static readonly Regex PartEightTable = new(
        @"(?<![A-Za-z0-9_])(WorkerProfiles|WorkerProfileVersions|WorkerGroupSettings|WorkerGroupSettingVersions)"
        + "(?![A-Za-z0-9_])", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SchemaDdl = new(
        @"^(CREATE\s+(UNIQUE\s+)?(TABLE|INDEX)|ALTER\s+TABLE|DROP\s+(TABLE|INDEX))(?![A-Za-z0-9_])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HistoryStatement = new(
        @"^(INSERT\s+INTO|DELETE\s+FROM|UPDATE)\s+`?__EFMigrationsHistory`?(?![A-Za-z0-9_])"
        + @"|^SELECT\b[^;]*?\bFROM\s+`?__EFMigrationsHistory`?(?![A-Za-z0-9_])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>"SELECT `w`.`Id`, … FROM `WorkerProfiles` AS `w`" and nothing more: no WHERE, JOIN or subquery.</summary>
    private static readonly Regex WholeTableSelect = new(
        @"^SELECT\s+[`\w.,\s]+?\s+FROM\s+`\w+`(\s+AS\s+`\w+`)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SelectKeyword = new(
        @"\bSELECT\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LeadingNoise = new(
        @"^(\s+|--(?=\s|$)[^\n]*(\n|$)|#[^\n]*(\n|$)|/\*(?!!).*?\*/)+",
        RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly ConcurrentQueue<Offence> Found = new();
    private static readonly AsyncLocal<string?> ClassOverride = new();
    private static IDisposable? _allListeners;

    /// <summary>One statement on a part 8 table, with the test that sent it.</summary>
    public sealed record Offence(string TestClass, string TestName, string Statement);

    /// <summary>The offences recorded so far; the guard's own tests read it.</summary>
    public static IReadOnlyCollection<Offence> Offences => Found.ToArray();

    /// <summary>Removes the offences of one (pretended) test class: the guard's own test cleans up after itself.</summary>
    public static void Forget(string testClass)
    {
        var keep = Found.Where(x => x.TestClass != testClass).ToArray();
        Found.Clear();
        foreach (var offence in keep) Found.Enqueue(offence);
    }

    /// <summary>
    /// Makes the commands of the current async flow count as sent by <paramref name="testClass"/> (the full name of a
    /// class). Only the guard's own test uses it, to send a statement "from outside part 8".
    /// </summary>
    public static IDisposable Pretend(string testClass)
    {
        ClassOverride.Value = testClass;
        return new Reset();
    }

    private sealed class Reset : IDisposable
    {
        public void Dispose() => ClassOverride.Value = null;
    }

    [OneTimeSetUp]
    public void StartListening() =>
        _allListeners = DiagnosticListener.AllListeners.Subscribe(new ListenerObserver());

    [OneTimeTearDown]
    public void FailOnPartEightTableStatements()
    {
        _allListeners?.Dispose();
        var offences = Offences;
        Assert.That(offences, Is.Empty, "Statements on part 8 tables outside part 8's own fixtures:\n"
            + string.Join("\n", offences.Select(x => $"- {x.TestClass}.{x.TestName}: {x.Statement}")));
    }

    /// <summary>Whether a statement of the given test is one the guard reports. Public so a test can pin the rules.</summary>
    public static bool IsOffence(string commandText, string? testClass)
    {
        if (!PartEightTable.IsMatch(commandText)) return false;
        if (commandText.Split(';').All(IsSchemaStatement)) return false;
        testClass ??= "";
        var lastDot = testClass.LastIndexOf('.');
        var ns = lastDot < 0 ? "" : testClass[..lastDot];
        if (ns == PartEightNamespace) return false;
        var isBaselineFixture = ns == NewTableGuard.PartThreeNamespace
                                && testClass[(lastDot + 1)..].Contains("Baseline", StringComparison.Ordinal);
        if (!isBaselineFixture) return true;
        // The baseline fixtures snapshot every table to diff the rows a change wrote: a whole-table read is their
        // harness, not tenant access. Any other statement of theirs (a filter, a join, a write) still counts.
        return !commandText.Split(';').All(IsSnapshotOrSchemaStatement);
    }

    private static bool IsSnapshotOrSchemaStatement(string statement) =>
        IsSchemaStatement(statement) || WholeTableSelect.IsMatch(LeadingNoise.Replace(statement, "").TrimEnd());

    /// <summary>A statement that is empty, migration-history bookkeeping, or schema DDL (as <see cref="NewTableGuard"/> reads it).</summary>
    private static bool IsSchemaStatement(string statement)
    {
        var body = LeadingNoise.Replace(statement, "").TrimEnd();
        if (body.Length == 0) return true;
        if (HistoryStatement.IsMatch(body)) return !PartEightTable.IsMatch(body);
        return SchemaDdl.IsMatch(body) && !SelectKeyword.IsMatch(body);
    }

    private static void Observe(string commandText)
    {
        var test = TestContext.CurrentContext.Test;
        var testClass = ClassOverride.Value ?? test.ClassName;
        if (IsOffence(commandText, testClass))
        {
            Found.Enqueue(new Offence(testClass ?? "(no test)", test.Name, commandText.ReplaceLineEndings(" ")));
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
