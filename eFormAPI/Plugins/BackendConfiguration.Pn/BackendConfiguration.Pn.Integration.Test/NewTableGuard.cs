using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// Compliance part 3 adds tables, and a tenant that has not switched the module on must never read or write one.
/// This fixture has no namespace, so NUnit runs it once around the whole assembly. It listens to every command
/// Entity Framework sends and records those that name a part 3 table, unless the test that sent it belongs to part 3
/// itself (namespace <c>BackendConfiguration.Pn.Integration.Test.ControlSets</c>), to part 2's switch-on tests (by
/// name prefix), or the command carries the tag <c>control-cleanup-probe</c>. Schema DDL from migrations (CREATE or
/// DROP TABLE, CREATE or DROP INDEX, ALTER TABLE without a SELECT, and plain statements on <c>__EFMigrationsHistory</c> that name no part 3 table) is not tenant access,
/// because every upgrading tenant runs the same migrations; a command is exempt only if EVERY statement in it is such
/// DDL, so a batch that also reads or writes a part 3 table is still reported. At the end of the run it fails with
/// the offending tests and statements. It touches no existing test and no base class.
/// Halebid keeps its places on the shared areas (part 6) and reads and writes them without the Compliance switch, so
/// its statements are exempt too: those of Halebid's own tests (namespace
/// <c>BackendConfiguration.Pn.Integration.Test.TailBite</c>), and, when they name no new table but the shared areas
/// (<c>PropertyLocations</c>, <c>PropertyLocationModules</c> and their versions), those carrying the tag
/// <c>tailbite-areas</c> (<c>TailBiteAreas.Tag</c>) and those of the one class that seeds Halebid areas with plain
/// inserts (<c>NotificationLogOverviewTests</c>, by its full name).
/// Kemi keeps its places on the shared areas too (R15, Kemi 6b), also without the Compliance switch: the statements of
/// Kemi's own tests (classes named <c>Chemical…</c> in the root test namespace) are exempt when they name no new table
/// but the shared areas.
/// </summary>
[SetUpFixture]
public sealed class NewTableGuard
{
    public const string PartThreeNamespace = "BackendConfiguration.Pn.Integration.Test.ControlSets";
    public const string CleanupProbeTag = "control-cleanup-probe";
    public const string TailBiteNamespace = "BackendConfiguration.Pn.Integration.Test.TailBite";
    public const string TailBiteAreasTag = BackendConfiguration.Pn.Services.TailBite.TailBiteAreas.Tag;
    public const string NotificationLogOverviewClass = "BackendConfiguration.Pn.Integration.Test.NotificationLogOverviewTests";
    public const string KemiNamespace = "BackendConfiguration.Pn.Integration.Test";
    public const string KemiClassPrefix = "Chemical";

    private const string CommandExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";

    private static readonly string[] PartTwoPrefixes =
        ["ComplianceModuleSwitchOn", "ComplianceTemplate", "ComplianceFolder", "LockedTemplate", "TemplateTranslation"];

    private static readonly Regex NewTable = new(
        @"(?<![A-Za-z0-9_])(ControlSets|ControlSetVersions|ControlSetTemplates|ControlSetTemplateVersions"
        + "|PropertyLocations|PropertyLocationVersions|PropertyLocationModules|PropertyLocationModuleVersions"
        + "|ControlRollouts|ControlRolloutVersions|ControlRolloutProperties|ControlRolloutPropertyVersions"
        + "|ControlRolloutRuns|ControlRolloutRunVersions|ControlTaskLinks|ControlTaskLinkVersions"
        + "|ControlTemplateDrafts|ControlTemplateDraftVersions|ControlOwnPointForms|ControlOwnPointFormVersions)"
        + "(?![A-Za-z0-9_])", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> SharedAreaTables =
        ["PropertyLocations", "PropertyLocationVersions", "PropertyLocationModules", "PropertyLocationModuleVersions"];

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
        @"^(\s+|--(?=\s|$)[^\n]*(\n|$)|#[^\n]*(\n|$)|/\*(?!!).*?\*/)+", RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly ConcurrentQueue<Offence> Found = new();
    private static readonly AsyncLocal<string?> ClassOverride = new();
    private static IDisposable? _allListeners;

    /// <summary>One statement on a new table, with the test that sent it.</summary>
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
    /// class). Only the guard's own test uses it, to send a statement "from outside part 3".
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
    public void FailOnNewTableStatements()
    {
        _allListeners?.Dispose();
        var offences = Offences;
        Assert.That(offences, Is.Empty, "Statements on part 3 tables outside part 3's own fixtures:\n"
            + string.Join("\n", offences.Select(x => $"- {x.TestClass}.{x.TestName}: {x.Statement}")));
    }

    /// <summary>Whether a statement of the given test is one the guard reports. Public so a test can pin the rules.</summary>
    public static bool IsOffence(string commandText, string? testClass)
    {
        if (!NewTable.IsMatch(commandText)) return false;
        if (commandText.Contains(CleanupProbeTag, StringComparison.Ordinal)) return false;
        if (commandText.Split(';').All(IsSchemaStatement)) return false;
        testClass ??= "";
        var lastDot = testClass.LastIndexOf('.');
        var ns = lastDot < 0 ? "" : testClass[..lastDot];
        var name = testClass[(lastDot + 1)..];
        if (ns == TailBiteNamespace) return false;
        var kemiTest = ns == KemiNamespace && name.StartsWith(KemiClassPrefix, StringComparison.Ordinal);
        if ((testClass == NotificationLogOverviewClass || kemiTest
             || commandText.Contains(TailBiteAreasTag, StringComparison.Ordinal))
            && NamesOnlySharedAreaTables(commandText)) return false;
        return ns != PartThreeNamespace && !PartTwoPrefixes.Any(x => name.StartsWith(x, StringComparison.Ordinal));
    }

    /// <summary>Every new table the command names is one of the shared-area tables Halebid uses.</summary>
    private static bool NamesOnlySharedAreaTables(string commandText) =>
        NewTable.Matches(commandText).All(m => SharedAreaTables.Contains(m.Groups[1].Value));

    /// <summary>A statement that is empty, migration-history bookkeeping, or schema DDL. A ';' inside a string only splits it into more fragments, which can only make the guard stricter.</summary>
    private static bool IsSchemaStatement(string statement)
    {
        var body = LeadingNoise.Replace(statement, "").TrimEnd();
        if (body.Length == 0) return true;
        // MySQL executable comments (/*!...*/) are not stripped above, so they can never hide a statement here.
        if (HistoryStatement.IsMatch(body)) return !NewTable.IsMatch(body);
        // CREATE TABLE ... [AS] SELECT reads a table, so a SELECT anywhere makes it more than schema DDL.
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
