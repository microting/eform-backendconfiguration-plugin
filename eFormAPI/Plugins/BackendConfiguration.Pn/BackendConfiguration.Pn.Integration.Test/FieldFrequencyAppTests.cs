namespace BackendConfiguration.Pn.Integration.Test;

using System.Collections.Concurrent;
using System.Globalization;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationCompliancesService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.FieldFrequency;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Google.Protobuf;
using global::Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;

/// <summary>
/// The app's reads of a task whose form has a field with a frequency: each round gets only its own fields and
/// answers, a left-out field is never sent, and a photo never lands on a left-out picture field.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyAppTests : FieldFrequencyRoundTestBase
{
    [Test]
    public async Task ListEvents_TwoRoundsOfOneTask_EachHasItsOwnFieldsAndAnswers()
    {
        var (round1, round2) = await TwoRoundsWithFrequencyAsync();
        await LeaveOutAsync(round1, "Utæt");
        await LeaveOutAsync(round2, "Måleraflæsning");
        // The app saves into a form it has opened; opening it makes the answer rows.
        await ReadFormAsync(round1.MicrotingSdkCaseId);
        var saved = await SaveInAppAsync(round1, "Bemærkning", "Kladde æøå");
        Assert.That(saved.Event, Is.Not.Null);

        var listed = await ListEventsAsync(Tue(1), Tue(2));

        var first = listed.Events.Single(x => x.ComplianceId == round1.Id);
        var second = listed.Events.Single(x => x.ComplianceId == round2.Id);
        Assert.That(Labels(first), Is.EqualTo(new[] { "Bemærkning", "Måleraflæsning", "Initialer" }));
        Assert.That(Labels(second), Is.EqualTo(new[] { "Bemærkning", "Utæt", "Initialer" }));
        Assert.That(Value(first, "Bemærkning"), Is.EqualTo("Kladde æøå"));
        Assert.That(Value(second, "Bemærkning"), Is.Empty, "the draft was saved on round 1 only");
    }

    [Test]
    public async Task ListEvents_And_GetEvent_LeftOutField_IsNotSent()
    {
        var (round1, round2) = await TwoRoundsWithFrequencyAsync();
        // a number and a checkbox: today both are sent with a default value ("0", "False") when unanswered
        await LeaveOutAsync(round1, "Måleraflæsning", "Utæt");
        await LeaveOutAsync(round2);

        var listed = await ListEventsAsync(Tue(1), Tue(2));
        var got = await GetEventAsync(round1);

        foreach (var evt in new[] { listed.Events.Single(x => x.ComplianceId == round1.Id), got.Event })
        {
            Assert.That(evt.Fields.Select(x => x.Id), Does.Not.Contain(Fields["Måleraflæsning"]));
            Assert.That(evt.Fields.Select(x => x.Id), Does.Not.Contain(Fields["Utæt"]));
            Assert.That(Labels(evt), Is.EqualTo(new[] { "Bemærkning", "Initialer" }));
        }

        Assert.That(Labels(listed.Events.Single(x => x.ComplianceId == round2.Id)),
            Is.EqualTo(new[] { "Bemærkning", "Måleraflæsning", "Utæt", "Initialer" }));
    }

    [Test]
    public async Task ListEvents_RoundWithNoFieldsDue_IsListed()
    {
        var (round1, round2) = await TwoRoundsWithFrequencyAsync();
        await LeaveOutAsync(round1);
        await LeaveOutAsync(round2, "Bemærkning", "Måleraflæsning", "Utæt", "Initialer");

        var listed = await ListEventsAsync(Tue(1), Tue(2));

        Assert.That(listed.Events.Select(x => x.ComplianceId), Is.EquivalentTo(new[] { round1.Id, round2.Id }),
            "a round with no fields due is not a round whose form is not deployed yet");
        Assert.That(listed.Events.Single(x => x.ComplianceId == round2.Id).Fields, Is.Empty);
        Assert.That(listed.Events.Single(x => x.ComplianceId == round1.Id).Fields, Has.Count.EqualTo(4));
    }

    [Test]
    public async Task UploadPhoto_WithoutFieldId_SkipsLeftOutPictureField()
    {
        var round = await RoundWithPhotoFieldsAsync();
        await LeaveOutAsync(round, "Foto 1");

        var uploaded = await UploadPhotoAsync(round, fieldId: 0);

        Assert.That(uploaded.StorageId, Is.Not.Empty);
        Assert.That(await PhotoRowsAsync(round, "Foto 1"), Is.Zero);
        Assert.That(await PhotoRowsAsync(round, "Foto 2"), Is.EqualTo(1), "the first picture field that is due");
    }

    [Test]
    public async Task UploadPhoto_ToLeftOutPictureField_SucceedsWithoutAttaching()
    {
        var round = await RoundWithPhotoFieldsAsync();
        await LeaveOutAsync(round, "Foto 1");

        var uploaded = await UploadPhotoAsync(round, Fields["Foto 1"]);

        Assert.That(uploaded.StorageId, Is.Not.Empty);
        Assert.That(await PhotoRowsAsync(round, "Foto 1"), Is.Zero);
        Assert.That(await PhotoRowsAsync(round, "Foto 2"), Is.Zero, "the photo is not moved to another field");
        AssertIgnoredValueLogged(round, "Foto 1", "UploadPhoto");
    }

    [Test]
    public async Task UploadPhoto_NoFrequencies_AttachesAsToday()
    {
        var round = await RoundWithPhotoFieldsAsync(frequency: false);

        await UploadPhotoAsync(round, fieldId: 0);
        await UploadPhotoAsync(round, Fields["Foto 2"]);

        Assert.That(await PhotoRowsAsync(round, "Foto 1"), Is.EqualTo(1));
        Assert.That(await PhotoRowsAsync(round, "Foto 2"), Is.EqualTo(1));
    }

    internal static string[] Labels(Event evt) => evt.Fields.Select(x => x.Label).ToArray();

    internal static string Value(Event evt, string label) => evt.Fields.Single(x => x.Label == label).Value;

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary>A round of w1 whose form also has two picture fields, "Foto 1" before "Foto 2".</summary>
    private async Task<Compliance> RoundWithPhotoFieldsAsync(bool frequency = true)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(1));
        await AddPictureFieldAsync("Foto 1", 6);
        await AddPictureFieldAsync("Foto 2", 7);
        if (frequency) await GiveFieldAFrequencyAsync("Utæt");
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        return await RoundAsync(Tue(1));
    }

    private async Task AddPictureFieldAsync(string label, int displayIndex)
    {
        var sdk = MicrotingDbContext!;
        var pictureType = await sdk.FieldTypes.Where(x => x.Type == Constants.FieldTypes.Picture)
            .Select(x => x.Id).FirstAsync();
        var field = await sdk.Fields.AsNoTracking().SingleAsync(x => x.Id == Fields["Bemærkning"]);
        field.Id = 0;
        field.FieldTypeId = pictureType;
        field.DisplayIndex = displayIndex;
        await field.Create(sdk);
        foreach (var translation in await sdk.FieldTranslations.AsNoTracking()
                     .Where(x => x.FieldId == Fields["Bemærkning"]).ToListAsync())
        {
            translation.Id = 0;
            translation.FieldId = field.Id;
            translation.Text = label;
            await translation.Create(sdk);
        }

        Fields.Add(label, field.Id);
    }

    private Task<UploadPhotoResponse> UploadPhotoAsync(Compliance round, int fieldId) =>
        RequestAsync((EventsGrpcService x) => x.UploadPhoto(new ChunkReader(
        [
            new UploadPhotoChunk
            {
                Meta = new UploadPhotoMeta
                {
                    EventId = EventIdText, Slot = 0, ContentType = "image/png", ClientTsUnix = ClientTs(round),
                    ComplianceId = round.Id, MicrotingSdkCaseId = round.MicrotingSdkCaseId, FieldId = fieldId
                }
            },
            new UploadPhotoChunk { Chunk = ByteString.CopyFrom(OnePixelPng) }
        ]), new AdhocCallContext()));

    private async Task<int> PhotoRowsAsync(Compliance round, string label)
    {
        await using var sdk = (await GetCore()).DbContextHelper.GetDbContext();
        return await sdk.FieldValues.AsNoTracking().CountAsync(x =>
            x.CaseId == round.MicrotingSdkCaseId && x.FieldId == Fields[label] && x.UploadedDataId != null);
    }

    private sealed class ChunkReader(IEnumerable<UploadPhotoChunk> items) : IAsyncStreamReader<UploadPhotoChunk>
    {
        private readonly Queue<UploadPhotoChunk> _items = new(items);
        public UploadPhotoChunk Current { get; private set; } = null!;

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (_items.Count == 0) return Task.FromResult(false);
            Current = _items.Dequeue();
            return Task.FromResult(true);
        }
    }
}

/// <summary>
/// Rounds without a case yet of a task with frequencies. The worker's list shows a round without a case only on a
/// day from today on, and its deploy pass normally gives it one; here that pass does nothing, as when it skipped
/// or failed the round. Such rounds are listed with the fields they will have, without any answer.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyPlannedRoundTests : FieldFrequencyRoundTestBase
{
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<EventDeployService>();
        services.AddTransient<IEventDeployService>(sp => new ListDeploysNothing(sp.GetRequiredService<EventDeployService>()));
    }

    /// <summary>
    /// A weekly task with a monthly field, one round with a case and two rounds without one yet: both are listed
    /// without answers, and only the one where the monthly field is due has it.
    /// </summary>
    [Test]
    public async Task ListEvents_RoundsWithoutCase_GetTheFieldsTheyWillHave_WithoutAnswers()
    {
        // Three Tuesdays from next week on: every round is in the future.
        await CreateWeeklyTaskAsync(Tue(6), Tue(8));
        // A weekly rule without a weekday list (as older tasks have): the calendar expands it over the whole
        // three-week window. A rule with a weekday list is expanded one week at a time, which is all the app
        // asks for, and would leave the later rounds out of this one list.
        // The monthly cycle counts from the first Tuesday of December (as after "this and following"), so Utæt is
        // due in the first round from the 1st Tuesday of each month: the 22nd and January 5th, not the 29th.
        await BackendConfigurationPnDbContext!.AreaRulePlannings.Where(x => x.Id == TaskId)
            .ExecuteUpdateAsync(x => x
                .SetProperty(a => a.RepeatWeekdaysCsv, (string?)null)
                .SetProperty(a => a.FieldCycleStartDate, (DateTime?)Tue(6).AddDays(-21))
                .SetProperty(a => a.FieldCycleForStartDate, (DateTime?)Tue(6)));
        await GiveFieldAFrequencyAsync("Utæt");
        await DeployRoundAsync(Tue(6));
        var round1 = await RoundAsync(Tue(6));
        await ReadFormAsync(round1.MicrotingSdkCaseId);
        await SaveInAppAsync(round1, "Bemærkning", "Kladde æøå");
        await RequestAsync((EventsGrpcService x) => x.SetComment(new SetCommentRequest
        {
            EventId = EventIdText, Text = "Kun første", ClientTsUnix = ClientTs(round1),
            ComplianceId = round1.Id, MicrotingSdkCaseId = round1.MicrotingSdkCaseId
        }, new AdhocCallContext()));

        var listed = await ListEventsAsync(Tue(6), Tue(8));

        // The calendar lists the rows without a case before the compliance rows, so compare by day.
        var events = listed.Events.OrderBy(x => x.PlanDayKey, StringComparer.Ordinal).ToList();
        Assert.That(events.Select(x => x.PlanDayKey), Is.EqualTo(new[] { Key(Tue(6)), Key(Tue(7)), Key(Tue(8)) }));
        var first = events[0];
        Assert.That(FieldFrequencyAppTests.Labels(first),
            Is.EqualTo(new[] { "Bemærkning", "Måleraflæsning", "Utæt", "Initialer" }));
        Assert.That(FieldFrequencyAppTests.Value(first, "Bemærkning"), Is.EqualTo("Kladde æøå"));
        Assert.That(first.Comment, Is.EqualTo("Kun første"));
        Assert.That(FieldFrequencyAppTests.Labels(events[1]),
            Is.EqualTo(new[] { "Bemærkning", "Måleraflæsning", "Initialer" }));
        Assert.That(FieldFrequencyAppTests.Labels(events[2]),
            Is.EqualTo(new[] { "Bemærkning", "Måleraflæsning", "Utæt", "Initialer" }));
        foreach (var planned in events.Skip(1))
        {
            Assert.That(planned.MicrotingSdkCaseId, Is.Zero, "the round has no case yet");
            Assert.That(planned.Fields.Select(x => x.Value), Is.All.Empty);
            Assert.That(planned.Comment, Is.Empty);
        }
    }

    /// <summary>The real deploy service, except that the list's deploy pass deploys nothing.</summary>
    private sealed class ListDeploysNothing(IEventDeployService inner) : IEventDeployService
    {
        public Task EnsureDeployedAsync(string propertyId, IReadOnlyCollection<string> boardIds, string fromDateKey,
            string toDateKey, int sdkSiteId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<EnsureComplianceResult?> EnsureComplianceForOccurrenceAsync(AreaRulePlanning areaRulePlanning,
            DateTime deadline, int sdkSiteId, CancellationToken cancellationToken = default,
            DateTime? originalDate = null) =>
            inner.EnsureComplianceForOccurrenceAsync(areaRulePlanning, deadline, sdkSiteId, cancellationToken,
                originalDate);

        public Task RepairEformForOpenOccurrencesAsync(AreaRulePlanning areaRulePlanning, int oldEformId,
            int newEformId, CancellationToken cancellationToken = default) =>
            inner.RepairEformForOpenOccurrencesAsync(areaRulePlanning, oldEformId, newEformId, cancellationToken);
    }
}

/// <summary>
/// The tenant of <see cref="FieldFrequencyTestBase"/> with the round-fields service registered, so the app and
/// the calendar know about frequencies. Which fields a round leaves out is set by the test with
/// <c>Core.CaseExcludeFields</c>, for every round it uses, so the answer does not depend on the due rule.
/// </summary>
public abstract class FieldFrequencyRoundTestBase : FieldFrequencyTestBase
{
    /// <summary>Every message the services logged, as "category: message".</summary>
    protected readonly ConcurrentQueue<string> Logged = new();

    [SetUp]
    public void ForgetEarlierTestsLogLines() => Logged.Clear();

    protected override void AddServices(IServiceCollection services)
    {
        services.AddSingleton<ILoggerProvider>(new CapturingLoggerProvider(Logged));
        services.AddTransient<IRoundFieldsService, RoundFieldsService>();
        services.AddScoped(_ => CreateFreshTimePlanningDbContext());
        services.AddTransient<IBackendConfigurationCompliancesService, BackendConfigurationCompliancesService>();
        // As DI builds it, with the round-fields service, and without S3.
        services.AddTransient(sp => new EventsGrpcService(
            sp.GetRequiredService<IBackendConfigurationCalendarService>(),
            sp.GetRequiredService<IBackendConfigurationPropertiesService>(),
            sp.GetRequiredService<IBackendConfigurationUserPropertyAccess>(),
            sp.GetRequiredService<IGrpcSiteResolver>(),
            sp.GetRequiredService<IEFormCoreService>(),
            sp.GetRequiredService<BackendConfigurationPnDbContext>(),
            sp.GetRequiredService<ItemsPlanningPnDbContext>(),
            sp.GetRequiredService<IEventDeployService>(),
            sp.GetRequiredService<ILogger<EventsGrpcService>>(),
            roundFieldsService: sp.GetRequiredService<IRoundFieldsService>())
        {
            PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask
        });
    }

    /// <summary>A value no log line may hold.</summary>
    protected const string UnloggedAnswer = "svar-der-aldrig-logges-42";

    protected string EventIdText => TaskId.ToString(CultureInfo.InvariantCulture);

    /// <summary>The app's tap time: 08:00 on the round's day.</summary>
    protected static long ClientTs(Compliance round) =>
        new DateTimeOffset(round.Deadline.Date.AddHours(8), TimeSpan.Zero).ToUnixTimeSeconds();

    /// <summary>
    /// Makes one field of the form monthly since long ago, as if it always had been, so the task uses frequencies
    /// and the due rule counts the field in every earlier round.
    /// </summary>
    protected async Task GiveFieldAFrequencyAsync(string label)
    {
        var longAgo = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var sdk = MicrotingDbContext!;
        await sdk.Fields.Where(x => x.Id == Fields[label]).ExecuteUpdateAsync(x => x
            .SetProperty(f => f.FrequencyUnit, FieldFrequencyUnit.Month).SetProperty(f => f.FrequencyEvery, 1)
            .SetProperty(f => f.CreatedAt, longAgo));
        await sdk.FieldVersions.Where(x => x.FieldId == Fields[label]).ExecuteDeleteAsync();
        sdk.FieldVersions.Add(new FieldVersion
        {
            FieldId = Fields[label], CheckListId = FormId, Version = 1, WorkflowState = "created",
            CreatedAt = longAgo, UpdatedAt = longAgo, FrequencyUnit = FieldFrequencyUnit.Month, FrequencyEvery = 1
        });
        await sdk.SaveChangesAsync();
    }

    /// <summary>One log line names the case and the field; no line holds <see cref="UnloggedAnswer"/>.</summary>
    protected void AssertIgnoredValueLogged(Compliance round, string field, string operation)
    {
        var all = string.Join("\n", Logged);
        Assert.That(Logged.Any(x => x.Contains($"EventsGrpcService.{operation}:")
                                    && x.Contains($"case {round.MicrotingSdkCaseId}")
                                    && x.Contains($"field {Fields[field]}")), Is.True, all);
        Assert.That(all, Does.Not.Contain(UnloggedAnswer));
    }

    /// <summary>The open rounds of w1 and w2 of a task whose form has a field with a frequency.</summary>
    protected async Task<(Compliance Round1, Compliance Round2)> TwoRoundsWithFrequencyAsync(
        RequiredField requiredField = RequiredField.OnThePage)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(2), requiredField);
        await GiveFieldAFrequencyAsync("Utæt");
        Assert.That(await CatchUpAsync(), Is.EqualTo(2));
        return (await RoundAsync(Tue(1)), await RoundAsync(Tue(2)));
    }

    /// <summary>Leaves exactly these fields out of the round; none leaves the whole form in.</summary>
    protected async Task LeaveOutAsync(Compliance round, params string[] labels)
    {
        var core = await GetCore();
        await core.CaseExcludeFields(round.MicrotingSdkCaseId, labels.Select(x => Fields[x]).ToList());
    }

    private sealed class CapturingLoggerProvider(ConcurrentQueue<string> target) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, target);
        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<string> target) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;

            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
                Func<TState, Exception?, string> format) =>
                target.Enqueue($"{category}: {format(state, error)}");
        }
    }
}
