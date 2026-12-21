#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.eForm.Infrastructure.Constants;
using Newtonsoft.Json;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The admin side of the shared calendar (p5s1): the tab's rows (properties with a control link, their sets with the
/// running count, the shown sets) and the calendar of one property in the admin's language, with the range rule's
/// 400 and the read failure's 500, neither echoing the reader's text. Module switched on; today is "Wed w4".
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedCalendarServiceListTests : SharedCalendarTestBase
{
    private const int Weeks = 6;

    private static readonly string[] ErrorKeys =
    [
        "SharedCalendarNotFound", "SharedCalendarDatesInvalid", "SharedCalendarRangeNotWeeks",
        "SharedCalendarRangeTooLong", "SharedCalendarRangeOutsideWindow", "SharedCalendarReadFailed"
    ];

    private readonly IUserService _admin = Substitute.For<IUserService>();
    private Language _danish = null!;

    /// <summary>While set, the week calendar answers a failure for the week starting on this Monday.</summary>
    private DateTime? _failingWeek;

    private int _group;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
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
                    ? Task.FromResult(new OperationDataResult<List<CalendarTaskResponseModel>>(false, "boom secret"))
                    : calendar.GetTasksForWeek(request);
            });
            return failingOne;
        });
        // The admin: its language is the one the calendar is read in.
        services.AddSingleton(_admin);
        SharedCalendarRegistrations.Add(services);
    }

    /// <summary>
    /// The next test's tenant set-up resolves the week calendar before this fixture's [SetUp] runs, so the failing
    /// week is cleared when a test ends, not when one starts.
    /// </summary>
    [TearDown]
    public void NoFailingWeek() => _failingWeek = null;

    [SetUp]
    public async Task AnAdminAndAGroup()
    {
        _danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        _admin.ClearReceivedCalls();
        _admin.UserId.Returns(1);
        _admin.GetCurrentUserLanguage().Returns(Task.FromResult(_danish));
        _group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
    }

    // ------------------------------------------------------------------ helpers

    private string From => Key(Day(1, DayOfWeek.Monday));

    private string To => Key(Day(Weeks, DayOfWeek.Sunday));

    private Task<OperationDataResult<List<SharedCalendarRowModel>>> ListAsync() =>
        RequestAsync((SharedCalendarService x) => x.ListAsync(CancellationToken.None));

    private Task<OperationDataResult<SharedCalendarModel>> CalendarAsync(string? from, string? to,
        int? propertyId = null) =>
        RequestAsync((SharedCalendarService x) =>
            x.GetCalendarAsync(propertyId ?? PropertyId, from, to, CancellationToken.None));

    private async Task<RunningControl> ControlAsync(string name, int? propertyId = null, int? group = null)
    {
        var template = await TemplateAsync(name, new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        return await SeedRunningControlAsync(propertyId ?? PropertyId, template, group ?? _group);
    }

    private async Task<int> SetOfAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.Where(x => x.Id == linkId)
            .Join(db.ControlRollouts, l => l.ControlRolloutId, r => r.Id, (_, r) => r.ControlSetId).SingleAsync();
    }

    private static string Danish(string key)
    {
        var assembly = typeof(EformBackendConfigurationPlugin).Assembly;
        var name = assembly.GetManifestResourceNames().Single(x => x.EndsWith("localization.json"));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var json = JsonDocument.Parse(stream);
        return json.RootElement.EnumerateArray()
            .Single(x => x.GetProperty("Key").GetString() == key)
            .GetProperty("LocalizedValue").GetProperty("da").GetString()!;
    }

    /// <summary>GET shared-calendars/{propertyId} through the controller: its status code and body.</summary>
    private Task<(int Status, OperationDataResult<SharedCalendarModel> Body)> GetThroughControllerAsync(string? from,
        string? to) =>
        RequestAsync(async (SharedCalendarService service) =>
        {
            var controller = new ComplianceSharedCalendarController(service, new KeyEchoLocalization())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            var body = await controller.Get(PropertyId, from, to);
            return (controller.Response.StatusCode, body);
        });

    /// <summary>Answers "[key]", so a test sees which key reached the client.</summary>
    private sealed class KeyEchoLocalization : IBackendConfigurationLocalizationService
    {
        public string GetString(string key) => $"[{key}]";
        public string GetString(string format, params object[] args) => $"[{format}]";
        public string GetStringWithFormat(string format, params object[] args) => $"[{format}]";
    }

    // ------------------------------------------------------------------ the tab's rows

    [Test]
    public async Task List_OnlyPropertiesWithControls_LockedSetFirst_CountsRunning()
    {
        // Testgården: a running control, and a paused one whose set is locked (its name sorts last).
        var running = await ControlAsync("kører");
        var paused = await ControlAsync("holder pause");
        var applied = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(new ControlPlanningActionModel
        {
            Action = ControlPlanningAction.Pause, LinkIds = [paused.LinkId]
        }));
        Assert.That(applied.Success, Is.True, applied.Message);
        Assert.That(applied.Model.Single().Success, Is.True, applied.Model.Single().Message);
        var runningSet = await SetOfAsync(running.LinkId);
        var lockedSet = await SetOfAsync(paused.LinkId);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlSets.Where(x => x.Id == lockedSet).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsLocked, true).SetProperty(x => x.Name, "Ø låst sæt"));
            await db.Properties.Where(x => x.Id == PropertyId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CHR, "123456"));
        }

        // A property named to sort first, with a running control.
        var first = await SeedPropertyAsync($"Aa først {Guid.NewGuid().ToString("N")[..6]}");
        var firstControl = await ControlAsync("først", first,
            await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", first, SiteId));
        var firstSet = await SetOfAsync(firstControl.LinkId);

        // Not listed: no control at all; only a removed link; a removed property with a live link.
        await SeedPropertyAsync($"Ab ingen {Guid.NewGuid().ToString("N")[..6]}");
        var onlyRemoved = await SeedPropertyAsync($"Ac fjernet link {Guid.NewGuid().ToString("N")[..6]}");
        var removedLink = await ControlAsync("fjernet link", onlyRemoved,
            await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", onlyRemoved, SiteId));
        var removedProperty = await SeedPropertyAsync($"Ad fjernet ejendom {Guid.NewGuid().ToString("N")[..6]}");
        await ControlAsync("fjernet ejendom", removedProperty,
            await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", removedProperty, SiteId));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == removedLink.LinkId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
            await db.Properties.Where(x => x.Id == removedProperty).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        var listed = await ListAsync();

        Assert.That(listed.Success, Is.True, listed.Message);
        Assert.That(listed.Model.Select(x => x.PropertyId), Is.EqualTo(new[] { first, PropertyId }),
            "only live properties with a live control link, by name");
        var row = listed.Model.Single(x => x.PropertyId == PropertyId);
        Assert.Multiple(() =>
        {
            Assert.That(row.PropertyName, Is.EqualTo("Testgården"));
            Assert.That(row.Chr, Is.EqualTo("123456"));
            Assert.That(row.Sets.Select(x => (x.ControlSetId, x.Name, x.IsLocked, x.ControlCount, x.RunningCount)),
                Is.EqualTo(new[]
                {
                    (lockedSet, "Ø låst sæt", true, 1, 0),
                    (runningSet, $"Sæt {running.TemplateId}", false, 1, 1)
                }), "locked first, then by name; the paused control does not run");
            Assert.That(row.ShownSetIds, Is.EqualTo(new[] { lockedSet, runningSet }), "the effective sets");
            Assert.That(row.Link, Is.Null, "no link before p5s2");
        });
        var firstRow = listed.Model.Single(x => x.PropertyId == first);
        Assert.That(firstRow.Sets.Select(x => (x.ControlSetId, x.ControlCount, x.RunningCount)),
            Is.EqualTo(new[] { (firstSet, 1, 1) }));
        Assert.That(firstRow.ShownSetIds, Is.EqualTo(new[] { firstSet }));
    }

    [Test]
    public async Task List_ShownSetIds_OnlySetsOfTheRow()
    {
        // A set whose only link on the property is removed keeps its history in the calendar, but is not a set of
        // the row, so it is not among the row's shown sets either.
        var kept = await ControlAsync("bliver");
        var gone = await ControlAsync("fjernes");
        var keptSet = await SetOfAsync(kept.LinkId);
        var goneSet = await SetOfAsync(gone.LinkId);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == gone.LinkId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        var effective = await RequestAsync((SharedCalendarReader x) => x.EffectiveSetsAsync(PropertyId,
            CancellationToken.None));
        Assert.That(effective.Select(x => x.Id), Does.Contain(goneSet), "the reader keeps the removed link's set");

        var listed = await ListAsync();

        Assert.That(listed.Success, Is.True, listed.Message);
        var row = listed.Model.Single(x => x.PropertyId == PropertyId);
        Assert.That(row.Sets.Select(x => x.ControlSetId), Is.EqualTo(new[] { keptSet }));
        Assert.That(row.ShownSetIds, Is.EqualTo(new[] { keptSet }), "only ids that are in Sets");
    }

    // ------------------------------------------------------------------ the calendar of one property

    [Test]
    public async Task GetCalendar_EqualsReaderInAdminLanguage()
    {
        var control = await ControlAsync("dansk navn");
        var english = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "en-US");
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var text = await sdk.CheckListTranslations.FirstOrDefaultAsync(x =>
                x.CheckListId == control.CheckListId && x.LanguageId == english.Id);
            if (text == null)
            {
                await sdk.CheckListTranslations.AddAsync(new CheckListTranslation
                {
                    CheckListId = control.CheckListId, LanguageId = english.Id, Text = "english name",
                    WorkflowState = Constants.WorkflowStates.Created
                });
            }
            else
            {
                text.Text = "english name";
                text.WorkflowState = Constants.WorkflowStates.Created;
            }

            await sdk.SaveChangesAsync();
        }

        _admin.GetCurrentUserLanguage().Returns(Task.FromResult(english));

        var answer = await CalendarAsync(From, To);
        var inEnglish = await RequestAsync((SharedCalendarReader x) => x.ReadAsync(PropertyId,
            DateOnly.Parse(From), DateOnly.Parse(To), english.Id, CancellationToken.None));

        Assert.That(answer.Success, Is.True, answer.Message);
        await _admin.Received().GetCurrentUserLanguage();
        Assert.That(JsonConvert.SerializeObject(answer.Model), Is.EqualTo(JsonConvert.SerializeObject(inEnglish)),
            "the reader's answer, in the admin's language");
        Assert.That(answer.Model.Entries, Has.Count.EqualTo(Weeks));
        Assert.That(answer.Model.Entries.Select(x => x.Control).Distinct(), Is.EqualTo(new[] { "english name" }));
    }

    [Test]
    public async Task GetCalendar_BadRange_400_WithKey()
    {
        await ControlAsync("datoer");
        var monday = Day(1, DayOfWeek.Monday);
        var cases = new (string? From, string? To, string Key)[]
        {
            ("2026-13-01", To, "SharedCalendarDatesInvalid"),
            (null, To, "SharedCalendarDatesInvalid"),
            (Key(monday.AddDays(1)), To, "SharedCalendarRangeNotWeeks"),
            (From, Key(monday.AddDays(42)), "SharedCalendarRangeTooLong"),
            ("2000-01-03", "2000-01-09", "SharedCalendarRangeOutsideWindow")
        };

        foreach (var (from, to, key) in cases)
        {
            var thrown = await Assert.ThrowsAsync<ComplianceRequestException>(() => CalendarAsync(from, to));
            Assert.That(thrown!.StatusCode, Is.EqualTo(400), $"{from}..{to}");
            Assert.That(thrown.ErrorKeys, Is.EqualTo(new[] { key }), $"{from}..{to}");

            // Through the controller: 400 with the key's text, as the client gets it.
            var (status, body) = await GetThroughControllerAsync(from, to);
            Assert.That(status, Is.EqualTo(400), $"{from}..{to}");
            Assert.That((body.Success, body.Message), Is.EqualTo((false, $"[{key}]")), $"{from}..{to}");
        }

        foreach (var key in ErrorKeys)
        {
            Assert.That(Danish(key), Is.Not.Empty, $"{key} is in localization.json");
        }
    }

    [Test]
    public async Task GetCalendar_UnknownProperty_404()
    {
        var thrown = await Assert.ThrowsAsync<ComplianceRequestException>(() => CalendarAsync(From, To, int.MaxValue));

        Assert.That(thrown!.StatusCode, Is.EqualTo(404));
        Assert.That(thrown.ErrorKeys, Is.EqualTo(new[] { "SharedCalendarNotFound" }));
    }

    [Test]
    public async Task GetCalendar_ReaderFails_500_ReadFailed_NeverEchoesTheReason()
    {
        await ControlAsync("fejl");
        _failingWeek = Day(3, DayOfWeek.Monday);

        var thrown = await Assert.ThrowsAsync<ComplianceRequestException>(() => CalendarAsync(From, To));
        Assert.That(thrown!.StatusCode, Is.EqualTo(500));
        Assert.That(thrown.ErrorKeys, Is.EqualTo(new[] { "SharedCalendarReadFailed" }));
        Assert.That(thrown.Message, Does.Not.Contain("boom").And.Not.Contain(Key(Day(3, DayOfWeek.Monday))));

        var (status, body) = await GetThroughControllerAsync(From, To);
        Assert.That(status, Is.EqualTo(500));
        Assert.That((body.Success, body.Message), Is.EqualTo((false, "[SharedCalendarReadFailed]")));
        Assert.That(body.Model, Is.Null);
    }
}
