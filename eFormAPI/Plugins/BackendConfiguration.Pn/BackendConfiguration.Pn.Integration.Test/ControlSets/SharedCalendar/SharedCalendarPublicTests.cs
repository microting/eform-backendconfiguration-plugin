#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Data.Common;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Newtonsoft.Json.Linq;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using SdkCore = eFormCore.Core;

/// <summary>
/// The anonymous shared calendar (p5s2, spec section 5): switch on, no user, no cookie; the code in the
/// <c>X-Calendar-Code</c> header. The allow-list answer, the empty and identical 404 of every dead code, the date
/// checks, the 60 s cache, a failing read (Review Focus 5), the brake, and that no log or Sentry event carries the
/// code. Today is "Wed w4"; the asked range is weeks 1-6.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedCalendarPublicTests : SharedCalendarTestBase
{
    private readonly IUserService _admin = Substitute.For<IUserService>();
    private readonly CommandCounter _commands = new();
    private readonly RecordingLoggerProvider _logs = new();
    private Language _danish = null!;
    private string _team = "";
    private string _completer = "";
    private RunningControl _control = null!;

    /// <summary>While set, the week calendar answers a failure for the week starting on this Monday.</summary>
    private DateTime? _failingWeek;

    /// <summary>While set, the SDK core cannot be reached (the answer's language lookup fails).</summary>
    private bool _sdkDown;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddSingleton(_admin);
        // The fixture's SDK core service, behind a switch that makes it fail.
        var inner = (IEFormCoreService)services.Last(x => x.ServiceType == typeof(IEFormCoreService))
            .ImplementationInstance!;
        var core = Substitute.For<IEFormCoreService>();
        core.GetCore().Returns(_ => _sdkDown
            ? Task.FromException<SdkCore>(new InvalidOperationException("sdk down"))
            : inner.GetCore());
        services.AddSingleton(core);
        services.AddLogging(x => x.AddProvider(_logs));
        services.AddScoped(_ => new BackendConfigurationPnDbContext(
            new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                .UseMySql(ConnectionStringFor("420_eform-backend-configuration-plugin"),
                    new MariaDbServerVersion(new Version(11, 2)), x => x.EnableRetryOnFailure())
                .AddInterceptors(_commands)
                .Options));
        services.AddTransient<IBackendConfigurationCalendarService>(sp =>
        {
            var calendar = ActivatorUtilities.CreateInstance<BackendConfigurationCalendarService>(sp);
            calendar.UtcNow = () => Clock.GetUtcNow().UtcDateTime;
            if (_failingWeek is not { } failing)
            {
                return calendar;
            }

            var failingOne = Substitute.For<IBackendConfigurationCalendarService>();
            failingOne.GetTasksForWeek(Arg.Any<CalendarTaskRequestModel>()).Returns(call =>
            {
                var request = call.Arg<CalendarTaskRequestModel>();
                return request.WeekStart == Key(failing)
                    ? Task.FromResult(new OperationDataResult<List<CalendarTaskResponseModel>>(false, "boom"))
                    : calendar.GetTasksForWeek(request);
            });
            return failingOne;
        });
        SharedCalendarRegistrations.Add(services);
    }

    /// <summary>Cleared when a test ends: the next tenant set-up resolves the week calendar before [SetUp].</summary>
    [TearDown]
    public void NoFailingWeek()
    {
        _failingWeek = null;
        _sdkDown = false;
    }

    [SetUp]
    public async Task ARunningControlWithNames()
    {
        _danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        _admin.UserId.Returns(7);
        _admin.GetCurrentUserLanguage().Returns(Task.FromResult(_danish));
        var suffix = Guid.NewGuid().ToString("N")[..6];
        _team = $"Hold Zebrafinke {suffix}";
        _completer = $"Anne Anden {suffix}";
        var group = await SeedWorkerTagAsync(_team, PropertyId, SiteId);
        var template = await TemplateAsync("Vandsystem", new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        _control = await SeedRunningControlAsync(PropertyId, template, group);
        var completer = await SeedSiteAsync(_completer, PropertyId);
        await SeedRoundAsync(_control.ItemPlanningId, PropertyId, Day(2, DayOfWeek.Wednesday), RoundKind.Done,
            siteId: completer);
        _logs.Clear();
    }

    // ------------------------------------------------------------------ helpers

    private string From => Key(Day(1, DayOfWeek.Monday));

    private string To => Key(Day(6, DayOfWeek.Sunday));

    private Task<PublicAnswer> GetAsync(string? code, string? from = null, string? to = null, string ip = ClientIp) =>
        GetPublicAsync(code, from ?? From, to ?? To, ip: ip);

    private static void AssertEmptyError(PublicAnswer answer, int status, string because = "")
    {
        Assert.That(answer.Status, Is.EqualTo(status), because);
        Assert.That(answer.Body, Is.Empty, because);
        Assert.That(answer.Headers["Cache-Control"], Is.EqualTo("no-store"), because);
        Assert.That(answer.Headers.ContainsKey("Content-Language"), Is.False, because);
    }

    private static string[] Keys(JToken token) => ((JObject)token).Properties().Select(x => x.Name)
        .OrderBy(x => x, StringComparer.Ordinal).ToArray();

    // ------------------------------------------------------------------ the answer

    [Test]
    public async Task Public_LiveLink_200_AllowListedAnswer_NoStore_ContentLanguage_NoNames()
    {
        var code = await CreateLinkAsync();

        var answer = await GetAsync(code);

        Assert.That(answer.Status, Is.EqualTo(200));
        Assert.That(answer.Headers["Cache-Control"], Is.EqualTo("no-store"));
        Assert.That(answer.Headers["Content-Language"], Is.EqualTo("da"));
        var json = JObject.Parse(answer.Body);
        Assert.That(Keys(json), Is.EqualTo(new[] { "entries", "from", "generatedAt", "property", "sets", "to" }));
        Assert.That(json["sets"]!.Select(Keys), Has.All.EqualTo(new[] { "key", "name" }));
        Assert.That(json["entries"]!, Is.Not.Empty);
        Assert.That(json["entries"]!.Select(Keys),
            Has.All.EqualTo(new[] { "control", "date", "doneOn", "group", "place", "set", "state" }));
        Assert.That(json["entries"]!.Count(x => (string?)x["state"] == "done"), Is.EqualTo(1), "the seeded round");
        Assert.That((string?)json["from"], Is.EqualTo(From));
        Assert.That((string?)json["to"], Is.EqualTo(To));
        Assert.That(answer.Body, Does.Not.Contain("Mads").And.Not.Contain("Medarbejder"), "no worker names");
        Assert.That(answer.Body, Does.Not.Contain(_team), "no team name");
        Assert.That(answer.Body, Does.Not.Contain(_completer), "no completer name");
        Assert.That(answer.Body, Does.Not.Contain(code));

        var other = await MicrotingDbContext!.Languages.AsNoTracking().FirstAsync(x => x.LanguageCode != "da");
        _admin.GetCurrentUserLanguage().Returns(Task.FromResult(other));
        var otherCode = await CreateLinkAsync();
        var otherAnswer = await GetAsync(otherCode);

        Assert.That(otherAnswer.Status, Is.EqualTo(200));
        Assert.That(otherAnswer.Headers["Content-Language"], Is.EqualTo("en-US"), "a link in any other language");
    }

    // ------------------------------------------------------------------ dead codes

    [TestCase("withdrawn")]
    [TestCase("withdrawnWithin60sOfCachedAnswer")]
    [TestCase("expired")]
    [TestCase("propertyDeleted")]
    public async Task Public_DeadLink_404_IdenticalToNeverCreated(string scene)
    {
        var code = await CreateLinkAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        switch (scene)
        {
            case "withdrawn":
                await WithdrawAsync();
                break;
            case "withdrawnWithin60sOfCachedAnswer":
                Assert.That((await GetAsync(code)).Status, Is.EqualTo(200), "an answer is cached");
                await WithdrawAsync();
                break;
            case "expired":
                await db.SharedCalendarLinks.Where(x => x.Code == code)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, Today.AddDays(-1)));
                break;
            case "propertyDeleted":
                await db.Properties.Where(x => x.Id == PropertyId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
                break;
        }

        var dead = await GetAsync(code);
        var neverCreated = await GetAsync(SharedCalendarService.NewCode());

        AssertEmptyError(dead, 404, scene);
        Assert.That(dead.Status, Is.EqualTo(neverCreated.Status));
        Assert.That(dead.Body, Is.EqualTo(neverCreated.Body));
        Assert.That(dead.Headers, Is.EquivalentTo(neverCreated.Headers));
    }

    private Task WithdrawAsync() =>
        RequestAsync((SharedCalendarService x) => x.WithdrawLinkAsync(PropertyId, CancellationToken.None));

    [Test]
    public async Task Public_OnExpiryDay_Works_DayAfter404()
    {
        var code = await CreateLinkAsync(Key(Today));

        Assert.That((await GetAsync(code)).Status, Is.EqualTo(200), "the end date is the link's last day");

        Clock.Advance(TimeSpan.FromDays(1));
        AssertEmptyError(await GetAsync(code), 404, "the day after");
    }

    // ------------------------------------------------------------------ request checks

    [TestCase("missing")]
    [TestCase("empty")]
    [TestCase("tooShort")]
    [TestCase("42Chars")]
    [TestCase("44Chars")]
    [TestCase("plusSign")]
    [TestCase("trailingNewline")]
    [TestCase("sqlInjection")]
    public async Task Public_MalformedCode_404_NoDatabaseQuery(string scene)
    {
        var live = await CreateLinkAsync();
        var code = scene switch
        {
            "missing" => null,
            "empty" => "",
            "tooShort" => live[..10],
            "42Chars" => live[..42],
            "44Chars" => live + "a",
            "plusSign" => live[..42] + "+",
            "trailingNewline" => live[..42] + "\n",
            _ => "' OR 1=1 -- ".PadRight(43, 'a')
        };
        BeforePublicAction = _commands.Reset;

        var answer = await GetAsync(code);

        AssertEmptyError(answer, 404);
        Assert.That(_commands.Count, Is.Zero, "no query after the switch");
    }

    [Test]
    public async Task Public_CodeInQueryOrPath_NotRead()
    {
        var code = await CreateLinkAsync();

        var answer = await GetPublicAsync(null, From, To, query: $"?code={code}&X-Calendar-Code={code}");

        AssertEmptyError(answer, 404, "the code is only read from the header");
        var type = typeof(PublicSharedCalendarController);
        var get = type.GetMethod(nameof(PublicSharedCalendarController.Get))!;
        Assert.Multiple(() =>
        {
            Assert.That(type.GetCustomAttribute<RouteAttribute>()!.Template, Does.Not.Contain("{"));
            Assert.That(get.GetCustomAttribute<HttpGetAttribute>()!.Template, Is.Null, "no path parameter");
            var parameter = get.GetParameters().Single(x => x.Name == "code");
            Assert.That(parameter.GetCustomAttribute<FromHeaderAttribute>()?.Name, Is.EqualTo("X-Calendar-Code"));
            Assert.That(parameter.GetCustomAttributes().Select(x => x.GetType()),
                Is.EqualTo(new[] { typeof(FromHeaderAttribute) }));
        });
    }

    [TestCase("missing")]
    [TestCase("notADate")]
    [TestCase("badMonth")]
    [TestCase("withTime")]
    [TestCase("notMonday")]
    [TestCase("tooLong")]
    [TestCase("outsideWindow")]
    public async Task Public_BadDates_400_NoParseException(string scene)
    {
        var code = await CreateLinkAsync();
        var monday = Day(1, DayOfWeek.Monday);
        var future = Today.AddYears(2);
        future = future.AddDays(-(((int)future.DayOfWeek + 6) % 7));
        (string? from, string? to) = scene switch
        {
            "missing" => (null, To),
            "notADate" => ("garbage", To),
            "badMonth" => ($"{monday.Year}-13-01", To),
            "withTime" => (From + "T00:00:00Z", To),
            "notMonday" => (Key(monday.AddDays(1)), To),
            "tooLong" => (From, Key(Day(7, DayOfWeek.Sunday))),
            _ => (Key(future), Key(future.AddDays(6)))
        };

        var answer = await GetPublicAsync(code, from, to);

        AssertEmptyError(answer, 400, scene);
        Assert.That(_logs.Entries.Where(x => x.Level >= LogLevel.Warning), Is.Empty, "nothing thrown or logged");
        AssertEmptyError(await GetPublicAsync("bad", from, to), 404, "the code is checked before the dates");
    }

    // ------------------------------------------------------------------ cache and failure

    [Test]
    public async Task Public_SecondRequestWithin60s_ServedFromCache()
    {
        var code = await CreateLinkAsync();
        var first = await GetAsync(code);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == PropertyId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "Omdøbt"));
        }

        var second = await GetAsync(code);
        var otherRange = await GetAsync(code, Key(Day(2, DayOfWeek.Monday)), Key(Day(7, DayOfWeek.Sunday)));

        Assert.That(first.Status, Is.EqualTo(200));
        Assert.That(second.Body, Is.EqualTo(first.Body), "the same answer, generatedAt included");
        Assert.That((string?)JObject.Parse(otherRange.Body)["property"], Is.EqualTo("Omdøbt"),
            "another range is read anew");
    }

    [Test]
    public async Task Public_ReaderFails_500_NotCached()
    {
        var code = await CreateLinkAsync();
        _failingWeek = Day(3, DayOfWeek.Monday);

        var failed = await GetAsync(code);

        AssertEmptyError(failed, 500);
        Assert.That(_logs.Entries.Count(x => x.Level == LogLevel.Error), Is.EqualTo(1), "logged once");

        _failingWeek = null;
        var answer = await GetAsync(code);

        Assert.That(answer.Status, Is.EqualTo(200), "the failure was not cached");
        Assert.That(JObject.Parse(answer.Body)["entries"]!, Is.Not.Empty);
    }

    [Test]
    public async Task Public_LanguageLookupFails_500_EmptyBody()
    {
        var code = await CreateLinkAsync();
        Assert.That((await GetAsync(code)).Status, Is.EqualTo(200), "the answer is cached");
        _sdkDown = true;

        var failed = await GetAsync(code);

        AssertEmptyError(failed, 500, "the endpoint's own 500, not the host's");
        Assert.That(_logs.Entries.Count(x => x.Level == LogLevel.Error), Is.EqualTo(1), "logged once");
        Assert.That(_logs.Entries.Select(x => x.Text), Has.None.Contains(code));
    }

    [Test]
    [NonParallelizable] // the Sentry hub is process-wide
    public async Task Public_LogsAndSentryHoldNoCode()
    {
        var events = new List<string>();
        string code;
        bool leftOnRequest;
        using (SentrySdk.Init(o =>
               {
                   o.Dsn = "https://0123456789abcdef0123456789abcdef@example.com/0";
                   o.AutoSessionTracking = false;
                   o.SendDefaultPii = true;
                   o.DisableUnobservedTaskExceptionCapture();
                   o.DisableAppDomainUnhandledExceptionCapture();
                   o.SetBeforeSend(e =>
                   {
                       // As the host's SentryMiddleware does: the event gets the request's headers as they are when
                       // the event is made. Without the controller's strip the code would be among them.
                       foreach (var header in LastPublicRequest?.Request.Headers ?? new HeaderDictionary())
                       {
                           e.Request.Headers[header.Key] = header.Value.ToString();
                       }

                       lock (events) events.Add(Serialise(e));
                       return null; // never leaves the process
                   });
               }))
        {
            code = await CreateLinkAsync();
            Assert.That((await GetAsync(code)).Status, Is.EqualTo(200));
            leftOnRequest = LastPublicRequest.Request.Headers.ContainsKey("X-Calendar-Code");
            _failingWeek = Day(3, DayOfWeek.Monday);
            Assert.That((await GetAsync(code, Key(Day(2, DayOfWeek.Monday)), Key(Day(7, DayOfWeek.Sunday)))).Status,
                Is.EqualTo(500));
            _failingWeek = null;
            await WithdrawAsync();
            Assert.That((await GetAsync(code)).Status, Is.EqualTo(404));
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(5));
        }

        Assert.That(events, Has.Count.GreaterThanOrEqualTo(1), "the 500 was reported, so the transport works");
        Assert.That(events, Has.All.Contains(ProbeUserAgent), "the events carry the request's headers");
        Assert.That(events, Has.None.Contains(code));
        Assert.That(_logs.Entries.Any(x => x.Level == LogLevel.Error), Is.True, "the 500 was logged");
        Assert.That(_logs.Entries.Select(x => x.Text), Has.None.Contains(code));
        Assert.That(leftOnRequest, Is.False, "taken off the request before anything can log or report it");
    }

    private static string Serialise(SentryEvent e)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            e.WriteTo(writer, null);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // ------------------------------------------------------------------ brake

    [Test]
    public async Task Public_Brake_ElevenRequests_429()
    {
        var code = await CreateLinkAsync();
        for (var i = 0; i < 10; i++)
        {
            Assert.That((await GetAsync(code)).Status, Is.EqualTo(200), $"request {i + 1}");
        }

        AssertEmptyError(await GetAsync(code), 429, "the eleventh within the minute");
        Assert.That((await GetAsync(code, ip: "203.0.113.11")).Status, Is.EqualTo(200), "another client");
        Assert.That((await GetPublicAsync(code, From, To, ip: "10.0.0.5", forwardedFor: "198.51.100.20")).Status,
            Is.EqualTo(200), "a client behind the ingress has its own key");
    }

    // ------------------------------------------------------------------ recorders

    /// <summary>Counts every command a plugin context runs, from the last <see cref="Reset"/>.</summary>
    private sealed class CommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Every log entry of every category: its level and text, the exception's included.</summary>
    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        private readonly List<(LogLevel Level, string Text)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Text)> Entries
        {
            get { lock (_entries) return _entries.ToList(); }
        }

        public void Clear()
        {
            lock (_entries) _entries.Clear();
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose() { }

        private sealed class Logger(RecordingLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (owner._entries)
                {
                    owner._entries.Add((logLevel, $"{category}: {formatter(state, exception)} {exception}"));
                }
            }
        }
    }
}
