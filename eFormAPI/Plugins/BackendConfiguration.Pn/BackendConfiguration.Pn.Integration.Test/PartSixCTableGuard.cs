using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// Compliance part 6c (R4, R14) links Adhoc areas and tank rules to the shared areas in AdhocAreaPlaces and
/// AreaRulePlaces, and records the switch's runs in SharedAreaSwitchRuns (with their Versions tables). Adhoc and the
/// slurry tanks have real tenants, so a test outside part 3's own fixtures (namespace
/// <see cref="NewTableGuard.PartThreeNamespace"/>, where the switch is turned on) must never read or write one:
/// today's Adhoc and tank paths reach those tables only through the shared-areas switch. Same mechanism as
/// <see cref="PartEightTableGuard"/>, which is not edited; schema DDL from migrations is exempt.
/// </summary>
[SetUpFixture]
public sealed class PartSixCTableGuard
{
    private const string CommandExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";

    private static readonly Regex PartSixCTable = new(
        @"(?<![A-Za-z0-9_])(AdhocAreaPlaces|AdhocAreaPlaceVersions|AreaRulePlaces|AreaRulePlaceVersions"
        + "|SharedAreaSwitchRuns|SharedAreaSwitchRunVersions)(?![A-Za-z0-9_])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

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

    /// <summary>One statement on a part 6c table, with the test that sent it.</summary>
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
    /// class). Only the guard's own test uses it, to send a statement "from outside part 6c".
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
    public void FailOnPartSixCTableStatements()
    {
        _allListeners?.Dispose();
        var offences = Offences;
        Assert.That(offences, Is.Empty, "Statements on part 6c tables outside part 6c's own fixtures:\n"
            + string.Join("\n", offences.Select(x => $"- {x.TestClass}.{x.TestName}: {x.Statement}")));
    }

    /// <summary>Whether a statement of the given test is one the guard reports. Public so a test can pin the rules.</summary>
    public static bool IsOffence(string commandText, string? testClass)
    {
        if (!PartSixCTable.IsMatch(commandText)) return false;
        if (commandText.Split(';').All(IsSchemaStatement)) return false;
        testClass ??= "";
        var lastDot = testClass.LastIndexOf('.');
        return (lastDot < 0 ? "" : testClass[..lastDot]) != NewTableGuard.PartThreeNamespace;
    }

    /// <summary>A statement that is empty, migration-history bookkeeping, or schema DDL (as <see cref="NewTableGuard"/> reads it).</summary>
    private static bool IsSchemaStatement(string statement)
    {
        var body = LeadingNoise.Replace(statement, "").TrimEnd();
        if (body.Length == 0) return true;
        if (HistoryStatement.IsMatch(body)) return !PartSixCTable.IsMatch(body);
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
