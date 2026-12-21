using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// Compliance part 5 (the shared calendar) adds the tables SharedCalendarLinks and SharedCalendarSets with their
/// Versions tables, and a tenant that has not switched the module on must never read or write one (spec baseline 2).
/// This fixture has no namespace, so NUnit runs it once around the whole assembly, beside <see cref="NewTableGuard"/>
/// and by the same mechanism (that class is not edited): it listens to every command Entity Framework sends and
/// records those that name a part 5 table, unless the test that sent it belongs to namespace
/// <see cref="NewTableGuard.PartThreeNamespace"/>, where every part 5 fixture lives. Schema DDL from migrations
/// (CREATE or DROP TABLE, CREATE or DROP INDEX, ALTER TABLE without a SELECT, and plain statements on
/// <c>__EFMigrationsHistory</c> that name no part 5 table) is not tenant access, because every upgrading tenant runs
/// the same migrations; a command is exempt only if EVERY statement in it is such DDL. At the end of the run it fails
/// with the offending tests and statements.
/// </summary>
[SetUpFixture]
public sealed class PartFiveTableGuard
{
    private const string CommandExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";

    private static readonly Regex PartFiveTable = new(
        @"(?<![A-Za-z0-9_])(SharedCalendarLinks|SharedCalendarLinkVersions|SharedCalendarSets|SharedCalendarSetVersions)"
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

    private static readonly ConcurrentQueue<Offence> Found = new();
    private static readonly AsyncLocal<string?> ClassOverride = new();
    private static IDisposable? _allListeners;

    /// <summary>One statement on a part 5 table, with the test that sent it.</summary>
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
    /// class). Only the guard's own test uses it, to send a statement "from outside part 5".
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
    public void FailOnPartFiveTableStatements()
    {
        _allListeners?.Dispose();
        var offences = Offences;
        Assert.That(offences, Is.Empty, "Statements on part 5 tables outside part 5's own fixtures:\n"
            + string.Join("\n", offences.Select(x => $"- {x.TestClass}.{x.TestName}: {x.Statement}")));
    }

    /// <summary>Whether a statement of the given test is one the guard reports. Public so a test can pin the rules.</summary>
    public static bool IsOffence(string commandText, string? testClass)
    {
        if (!PartFiveTable.IsMatch(commandText)) return false;
        if (commandText.Split(';').All(IsSchemaStatement)) return false;
        testClass ??= "";
        var lastDot = testClass.LastIndexOf('.');
        var ns = lastDot < 0 ? "" : testClass[..lastDot];
        return ns != NewTableGuard.PartThreeNamespace;
    }

    /// <summary>A statement that is empty, migration-history bookkeeping, or schema DDL (as <see cref="NewTableGuard"/> reads it).</summary>
    private static bool IsSchemaStatement(string statement)
    {
        var body = LeadingNoise.Replace(statement, "").TrimEnd();
        if (body.Length == 0) return true;
        if (HistoryStatement.IsMatch(body)) return !PartFiveTable.IsMatch(body);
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
