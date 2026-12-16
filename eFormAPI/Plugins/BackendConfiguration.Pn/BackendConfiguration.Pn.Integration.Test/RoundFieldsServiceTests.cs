namespace BackendConfiguration.Pn.Integration.Test;

using System.Data.Common;
using BackendConfiguration.Pn.Services.FieldFrequency;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Settings = Microting.eForm.Dto.Settings;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NSubstitute;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using SdkCore = eFormCore.Core;

/// <summary>
/// Which earlier rounds count, and which fields they have, for <see cref="RoundFieldsService"/>. The task, its
/// rows, cases, moves and frequencies are written straight to the databases, so every test states exactly the
/// history it needs. Rounds dated today or later count without a row; most tests are in 2027 for that reason.
/// </summary>
[TestFixture]
public class RoundFieldsServiceTests : TestBaseSetup
{
    private static readonly DateTime LongAgo = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private SdkCore _core = null!;
    private int _formId;
    /// <summary>Field ids: "Ugentlig", "Månedlig", "Altid".</summary>
    private Dictionary<string, int> _fields = null!;
    private AreaRulePlanning _task = null!;
    private Planning _planning = null!;
    private CaptureLogger _logger = null!;

    private int Weekly => _fields["Ugentlig"];
    private int Monthly => _fields["Månedlig"];
    private int Always => _fields["Altid"];

    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [SetUp]
    public async Task SetUpForm()
    {
        _core = await GetCore();
        _logger = new CaptureLogger();
        _formId = await _core.TemplateCreate(await _core.TemplateFromXml(FormXml));
        var formIds = await MicrotingDbContext!.CheckLists.Where(x => x.Id == _formId || x.ParentId == _formId)
            .Select(x => (int?)x.Id).ToListAsync();
        var fieldIds = await MicrotingDbContext.Fields.Where(x => formIds.Contains(x.CheckListId))
            .Select(x => x.Id).ToListAsync();
        // The labels are stored as translations, one per language; the form has only Danish.
        _fields = (await MicrotingDbContext.FieldTranslations.Where(x => fieldIds.Contains(x.FieldId))
                .Select(x => new { x.FieldId, x.Text }).ToListAsync())
            .DistinctBy(x => x.FieldId).ToDictionary(x => x.Text, x => x.FieldId);
    }

    [TearDown]
    public async Task RestoreSkipCloudDeploy()
    {
        // Null when SetUp failed before the core started; its own error is then the one to see.
        if (_core != null) await _core.SetSdkSetting(Settings.skipCloudDeploy, "true");
    }

    // ------------------------------------------------------------------ UsesFrequencies

    [Test]
    public async Task UsesFrequencies_TrueWithAFieldFrequency_ComplianceOn_AndSkipCloudDeploy()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);

        Assert.That(await Service().UsesFrequencies(_task, _formId), Is.True);
    }

    [TestCase(false, true, true, TestName = "UsesFrequencies_FalseWhen(no field has one)")]
    [TestCase(true, false, true, TestName = "UsesFrequencies_FalseWhen(compliance off)")]
    [TestCase(true, true, false, TestName = "UsesFrequencies_FalseWhen(skipCloudDeploy off)")]
    public async Task UsesFrequencies_FalseWhen(bool hasFrequency, bool compliance, bool skipCloudDeploy)
    {
        await CreateTaskAsync(D(2027, 1, 1));
        if (hasFrequency) await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        _task.ComplianceEnabled = compliance;
        // Restored in TearDown: the SDK database is shared by the fixture's tests.
        await _core.SetSdkSetting(Settings.skipCloudDeploy, skipCloudDeploy ? "true" : "false");

        Assert.That(await Service().UsesFrequencies(_task, _formId), Is.False);
        Assert.That(await ExcludedOnAsync(D(2027, 1, 8)), Is.Empty);
    }

    [Test]
    public async Task NoFrequencies_ReturnsEmpty_WithoutReadingCompliances()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        await AddRowAsync(D(2027, 1, 1), RowState.Live);
        var recorder = new CommandRecorder();

        var excluded = await Service(recorder).GetExcludedFieldIds(_task, _formId, D(2027, 1, 8));

        Assert.That(excluded, Is.Empty);
        Assert.That(recorder.Commands.Where(x => x.Contains("Compliances")), Is.Empty);
    }

    // ------------------------------------------------------------------ which earlier rounds count

    /// <summary>
    /// The first round has every field. The monthly field is then due a week later only if the first round does
    /// not count. Every row of the table in the spec's section 2.
    /// </summary>
    [TestCase("live", true)]
    [TestCase("removed, case 100", true)]
    [TestCase("removed, case open", false)]
    [TestCase("no row, catch-up will create it", true)]
    [TestCase("no row, won't be created", false)]
    [TestCase("deleted exception", false)]
    public async Task RoundCounts(string state, bool counts)
    {
        // Rounds before 17 Sep 2026 are never created by the catch-up; 2 Oct 2026 is after it and in the past.
        var first = state == "no row, won't be created" ? D(2026, 9, 4) : D(2026, 10, 2);
        await CreateTaskAsync(first);
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        switch (state)
        {
            case "live": await AddRowAsync(first, RowState.Live); break;
            case "removed, case 100": await AddRowAsync(first, RowState.Completed); break;
            case "removed, case open": await AddRowAsync(first, RowState.Withdrawn); break;
            case "deleted exception":
                await AddRowAsync(first, RowState.Live);
                await AddExceptionAsync(first, newDate: null, deleted: true);
                break;
        }

        var excluded = await ExcludedOnAsync(first.AddDays(7));

        Assert.That(excluded.Contains(Monthly), Is.EqualTo(counts));
        Assert.That(excluded, Does.Not.Contain(Always));
    }

    [Test]
    public async Task FrequencyChanged_RoundDatedBefore_UsesOldVersion()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        // Monthly until 10 Mar, every 3 months from then.
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 3,
            (LongAgo, FieldFrequencyUnit.Month, 1), (D(2027, 3, 10), FieldFrequencyUnit.Month, 3));

        // Fri 5 Mar is the monthly field's March date; every 3 months it would wait for 2 Apr.
        Assert.That(await ExcludedOnAsync(D(2027, 3, 5)), Does.Not.Contain(Monthly));
        Assert.That(await ExcludedOnAsync(D(2027, 3, 12)), Does.Contain(Monthly));
        Assert.That(await ExcludedOnAsync(D(2027, 4, 2)), Does.Not.Contain(Monthly));
    }

    [Test]
    public async Task FrequencyChanged_RoundOlderThanFirstVersion_UsesFirstVersion()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        // The first version was saved on 1 Feb, as every 2 weeks; the round of 8 Jan is older.
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1,
            (D(2027, 2, 1), FieldFrequencyUnit.Week, 2), (D(2027, 3, 1), FieldFrequencyUnit.Month, 1));

        Assert.That(await ExcludedOnAsync(D(2027, 1, 8)), Does.Contain(Monthly));
        Assert.That(await ExcludedOnAsync(D(2027, 1, 15)), Does.Not.Contain(Monthly));
    }

    /// <summary>Review focus 4: a field added to the form after the task started is due in the next round.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task FieldAddedAfterTaskStarted_IsDueInNextRound(bool addedAfterTheRounds)
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        await AddRowAsync(D(2027, 1, 5), RowState.Completed);
        await AddRowAsync(D(2027, 1, 12), RowState.Live);
        if (addedAfterTheRounds)
        {
            await MicrotingDbContext!.Fields.Where(x => x.Id == Monthly)
                .ExecuteUpdateAsync(x => x.SetProperty(f => f.CreatedAt, DateTime.UtcNow.AddHours(1)));
        }

        var excluded = await ExcludedOnAsync(D(2027, 1, 19));

        Assert.That(excluded.Contains(Monthly), Is.EqualTo(!addedAfterTheRounds));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task CycleStart_AppliesOnlyWhile_ForStartDateEqualsStartDate(bool forStartDateEqualsStartDate)
    {
        await CreateTaskAsync(D(2027, 1, 1));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        // The cycle counts from Fri 18 Dec 2026, the 3rd Friday: the monthly field is then due 15 Jan, not 1 Jan.
        _task.FieldCycleStartDate = D(2026, 12, 18);
        _task.FieldCycleShift = 0;
        _task.FieldCycleForStartDate = forStartDateEqualsStartDate ? D(2027, 1, 1) : D(2026, 12, 25);

        var excluded = await ExcludedOnAsync(D(2027, 1, 15));

        Assert.That(excluded.Contains(Monthly), Is.EqualTo(!forStartDateEqualsStartDate));
    }

    /// <summary>
    /// A task every 3 months from 15 Jan 2027, its 15 Apr round moved back to 30 Mar with "this and following".
    /// The 6-month field counts whole months from January, moved back one: December and June.
    /// </summary>
    [Test]
    public async Task Cycle_AfterThisAndFollowing_UsesSavedStartShiftAndCurrentStart()
    {
        await CreateTaskAsync(D(2027, 3, 30), RepeatType.Month, every: 3);
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 6);
        _task.FieldCycleStartDate = D(2027, 1, 15);
        _task.FieldCycleForStartDate = D(2027, 3, 30);
        _task.FieldCycleShift = -1;
        // The round before the move, from the old pattern.
        await AddRowAsync(D(2027, 1, 15), RowState.Completed);

        Assert.That(await ExcludedOnAsync(D(2027, 3, 30)), Does.Contain(Monthly));
        Assert.That(await ExcludedOnAsync(D(2027, 6, 28)), Does.Not.Contain(Monthly));
    }

    [Test]
    public async Task RoundsWithoutRow_HaveTheFieldsTheRuleGivesThem()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);

        var withField = new List<DateTime>();
        for (var day = D(2027, 1, 1); day <= D(2027, 1, 29); day = day.AddDays(7))
        {
            if (!(await ExcludedOnAsync(day)).Contains(Monthly)) withField.Add(day);
        }

        Assert.That(withField, Is.EqualTo(new[] { D(2027, 1, 1) }));
    }

    /// <summary>
    /// Tue 26 Jan was moved to Fri 5 Feb and opened there before the field got a frequency, so its row has no
    /// original date. The round of 2 Feb, the monthly field's date, was deleted. Counted on 26 Jan, no round since
    /// 2 Feb has the field, so 9 Feb gets it; counted on 5 Feb it would not.
    /// </summary>
    [Test]
    public async Task RowOnShownDate_FromBeforeTheFrequency_CountsOnItsOriginalDate()
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await AddExceptionAsync(D(2027, 1, 26), newDate: D(2027, 2, 5));
        var row = await AddRowAsync(D(2027, 2, 5), RowState.Live);
        await AddExceptionAsync(D(2027, 2, 2), newDate: null, deleted: true);
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);

        Assert.That(await ExcludedOnAsync(D(2027, 2, 9)), Does.Not.Contain(Monthly));
        Assert.That(await FindRowIdAsync(D(2027, 1, 26)), Is.EqualTo(row.Id));
    }

    // ------------------------------------------------------------------ ToOriginalDate and FindRow

    [TestCase("moved here", 12)]
    [TestCase("not moved", 15)]
    [TestCase("move was undone", 15)]
    [TestCase("task without frequencies", 15)]
    public async Task ToOriginalDate(string history, int expectedDay)
    {
        await CreateTaskAsync(D(2027, 1, 5));
        if (history != "task without frequencies") await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        if (history is "moved here" or "task without frequencies")
            await AddExceptionAsync(D(2027, 1, 12), newDate: D(2027, 1, 15));
        if (history == "move was undone") await AddExceptionAsync(D(2027, 1, 12), newDate: null);

        var original = await Service().ToOriginalDate(_task, _formId, D(2027, 1, 15));

        Assert.That(original.Date, Is.EqualTo(D(2027, 1, expectedDay)));
    }

    [TestCase("row with OriginalDate")]
    [TestCase("row from before, not moved")]
    [TestCase("row from before, opened on its new day")]
    [TestCase("row from before, moved afterwards")]
    public async Task FindRow(string history)
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        var row = history switch
        {
            "row with OriginalDate" => await AddRowAsync(D(2027, 1, 15), RowState.Live, originalDate: D(2027, 1, 12)),
            "row from before, opened on its new day" => await AddRowAsync(D(2027, 1, 15), RowState.Live),
            _ => await AddRowAsync(D(2027, 1, 12), RowState.Live)
        };
        if (history != "row from before, not moved") await AddExceptionAsync(D(2027, 1, 12), newDate: D(2027, 1, 15));

        Assert.That(await FindRowIdAsync(D(2027, 1, 12)), Is.EqualTo(row.Id));
        Assert.That(await FindRowIdAsync(D(2027, 1, 15)), Is.Null);
    }

    [TestCase(new[] { RowState.Withdrawn, RowState.Completed, RowState.Live }, RowState.Live)]
    [TestCase(new[] { RowState.Withdrawn, RowState.Completed }, RowState.Completed)]
    [TestCase(new[] { RowState.Withdrawn }, RowState.Withdrawn)]
    public async Task FindRow_SeveralRowsForOneDate_LiveThenCompletedThenWithdrawn(RowState[] states, RowState expected)
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        var rows = new Dictionary<RowState, Compliance>();
        var shownOn = D(2027, 1, 13);
        foreach (var state in states)
        {
            rows[state] = await AddRowAsync(shownOn, state, originalDate: D(2027, 1, 12));
            shownOn = shownOn.AddDays(1);
        }

        Assert.That(await FindRowIdAsync(D(2027, 1, 12)), Is.EqualTo(rows[expected].Id));
    }

    [Test]
    public async Task FrequencyRemoved_RowsWithOriginalDate_AreStillFoundByIt()
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await AddExceptionAsync(D(2027, 1, 12), newDate: D(2027, 1, 15));
        var row = await AddRowAsync(D(2027, 1, 15), RowState.Live, originalDate: D(2027, 1, 12));
        // The field had a frequency when the row was made; now it has none.
        await SetFrequencyAsync(Monthly, null, null, (LongAgo, FieldFrequencyUnit.Month, 1), (D(2027, 1, 20), null, null));
        Assert.That(await Service().UsesFrequencies(_task, _formId), Is.False);

        Assert.That(await FindRowIdAsync(D(2027, 1, 12)), Is.EqualTo(row.Id));
        Assert.That(await FindRowIdAsync(D(2027, 1, 15)), Is.Null);
        Assert.That((await Service().ToOriginalDate(_task, _formId, D(2027, 1, 15))).Date, Is.EqualTo(D(2027, 1, 12)));
    }

    [Test]
    public async Task NoFrequencies_FindRow_MatchesTheDeadline()
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await AddExceptionAsync(D(2027, 1, 12), newDate: D(2027, 1, 15));
        var row = await AddRowAsync(D(2027, 1, 15), RowState.Live);

        Assert.That(await FindRowIdAsync(D(2027, 1, 15)), Is.EqualTo(row.Id));
        Assert.That(await FindRowIdAsync(D(2027, 1, 12)), Is.Null);
    }

    /// <summary>
    /// Tue 12 Jan was opened, then withdrawn (the task was paused), then moved to Fri 15 Jan and opened there
    /// before the field got a frequency. The withdrawn row is not the round's row, so it does not stop the row on
    /// 15 Jan from being matched to 12 Jan; the live row is then the round's row.
    /// </summary>
    [Test]
    public async Task FindRow_WithdrawnRowOnTheOriginalDate_DoesNotHideTheMovedRow()
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await AddRowAsync(D(2027, 1, 12), RowState.Withdrawn);
        await AddExceptionAsync(D(2027, 1, 12), newDate: D(2027, 1, 15));
        var moved = await AddRowAsync(D(2027, 1, 15), RowState.Live);
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);

        Assert.That(await FindRowIdAsync(D(2027, 1, 12)), Is.EqualTo(moved.Id));
        Assert.That(await FindRowIdAsync(D(2027, 1, 15)), Is.Null);
    }

    // ------------------------------------------------------------------ ApplyToCase and RecalculateOpenRounds

    [Test]
    public async Task ApplyToCase_LeavesOutTheFieldsNotDue()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        var caseId = await CreateCaseAsync(RowState.Live);

        await Service().ApplyToCase(_task, _formId, caseId, D(2027, 1, 8));

        Assert.That(await ExcludedAsync(caseId), Is.EquivalentTo(new[] { Monthly }));
    }

    [Test]
    public async Task ApplyToCase_NoFrequencies_WritesNothing()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        var caseId = await CreateCaseAsync(RowState.Live);

        await Service().ApplyToCase(_task, _formId, caseId, D(2027, 1, 8));

        Assert.That(await MicrotingDbContext!.CaseExcludedFields.CountAsync(x => x.CaseId == caseId), Is.Zero);
    }

    [Test]
    public async Task ApplyToCase_WhenLookupThrows_LogsErrorAndKeepsWholeForm()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        var caseId = await CreateCaseAsync(RowState.Live);
        var failing = new CommandRecorder { FailOn = "Compliances" };

        // Throwing here fails the test.
        await Service(failing).ApplyToCase(_task, _formId, caseId, D(2027, 1, 8));

        Assert.That(failing.Commands.Any(x => x.Contains("Compliances")), Is.True, "the lookup did not fail");

        Assert.That(await ExcludedAsync(caseId), Is.Empty);
        Assert.That(_logger.Levels, Does.Contain(LogLevel.Error));
    }

    /// <summary>
    /// The write fails after its first left-out field was saved: the case gets its whole form back. A database
    /// trigger refuses the second row for this case.
    /// </summary>
    [Test]
    public async Task ApplyToCase_WhenWriteFailsHalfway_GivesBackTheWholeForm()
    {
        await CreateTaskAsync(D(2027, 1, 1));
        await SetFrequencyAsync(Weekly, FieldFrequencyUnit.Week, 2);
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        var caseId = await CreateCaseAsync(RowState.Live);
        var trigger = $"round_fields_test_{caseId}";
        await MicrotingDbContext!.Database.ExecuteSqlRawAsync(
            $"CREATE TRIGGER {trigger} BEFORE INSERT ON CaseExcludedFields FOR EACH ROW BEGIN " +
            $"IF NEW.CaseId = {caseId} AND (SELECT COUNT(*) FROM CaseExcludedFields WHERE CaseId = NEW.CaseId) >= 1 " +
            "THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'test: the second left-out field fails'; END IF; END");
        try
        {
            // 8 Jan: neither the 2-weekly nor the monthly field is due, so two rows are written.
            await Service().ApplyToCase(_task, _formId, caseId, D(2027, 1, 8));
        }
        finally
        {
            await MicrotingDbContext.Database.ExecuteSqlRawAsync($"DROP TRIGGER IF EXISTS {trigger}");
        }

        Assert.That(await MicrotingDbContext.CaseExcludedFields.CountAsync(x => x.CaseId == caseId), Is.EqualTo(1),
            "the first left-out field was saved before the write failed");
        Assert.That(await ExcludedAsync(caseId), Is.Empty);
        Assert.That(_logger.Levels, Does.Contain(LogLevel.Error));
    }

    /// <summary>
    /// The monthly field's February round (2 Feb) was deleted after 9 Feb was completed and while 16 and 23 Feb
    /// were open without the field. The first open round gains it, the next keeps waiting, the completed round and
    /// the answers stay as they are.
    /// </summary>
    [Test]
    public async Task RecalculateOpenRounds_AddsDueField_KeepsAnswersAndCompletedRounds()
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        await AddRowAsync(D(2027, 1, 5), RowState.Completed);
        foreach (var day in new[] { 12, 19, 26 })
            await AddRowAsync(D(2027, 1, day), RowState.Completed, excluded: [Monthly]);
        await AddExceptionAsync(D(2027, 2, 2), newDate: null, deleted: true);
        var completed = await AddRowAsync(D(2027, 2, 9), RowState.Completed, excluded: [Monthly]);
        var gains = await AddRowAsync(D(2027, 2, 16), RowState.Live, excluded: [Monthly]);
        var waits = await AddRowAsync(D(2027, 2, 23), RowState.Live, excluded: [Monthly]);
        await new FieldValue { CaseId = gains.MicrotingSdkCaseId, FieldId = Always, Value = "17" }
            .Create(MicrotingDbContext!);

        await Service().RecalculateOpenRounds(_task, _formId);

        Assert.That(await ExcludedAsync(gains.MicrotingSdkCaseId), Is.Empty);
        Assert.That(await ExcludedAsync(waits.MicrotingSdkCaseId), Is.EquivalentTo(new[] { Monthly }));
        Assert.That(await ExcludedAsync(completed.MicrotingSdkCaseId), Is.EquivalentTo(new[] { Monthly }));
        Assert.That(await MicrotingDbContext!.FieldValues.AsNoTracking()
                .Where(x => x.CaseId == gains.MicrotingSdkCaseId).Select(x => x.Value).ToListAsync(),
            Is.EqualTo(new[] { "17" }));
    }

    /// <summary>
    /// Two workers' cases for the round of 12 Jan, left out differently. The round of 5 Jan was deleted, so both
    /// fields are due on 12 Jan, and each case gains what it misses.
    /// </summary>
    [Test]
    public async Task RecalculateOpenRounds_EveryCaseOfARound_GainsWhatItMisses()
    {
        await CreateTaskAsync(D(2027, 1, 5));
        await SetFrequencyAsync(Weekly, FieldFrequencyUnit.Week, 1);
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        await AddExceptionAsync(D(2027, 1, 5), newDate: null, deleted: true);
        var first = await AddRowAsync(D(2027, 1, 12), RowState.Live, excluded: [Monthly]);
        var second = await AddRowAsync(D(2027, 1, 13), RowState.Live, originalDate: D(2027, 1, 12),
            excluded: [Monthly, Weekly]);

        await Service().RecalculateOpenRounds(_task, _formId);

        Assert.That(await ExcludedAsync(first.MicrotingSdkCaseId), Is.Empty);
        Assert.That(await ExcludedAsync(second.MicrotingSdkCaseId), Is.Empty);
    }

    // ------------------------------------------------------------------ the history

    public enum RowState { Live, Completed, Withdrawn }

    private RoundFieldsService Service(CommandRecorder? recorder = null)
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(_core));
        var options = new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseMySql(ConnectionStringFor("420_eform-backend-configuration-plugin"),
                new MariaDbServerVersion(new Version(11, 2)));
        if (recorder != null) options.AddInterceptors(recorder);
        return new RoundFieldsService(new BackendConfigurationPnDbContext(options.Options), ItemsPlanningPnDbContext!,
            coreHelper, _logger);
    }

    /// <summary>A task with compliance on; weekly on the start date's weekday unless told otherwise.</summary>
    private async Task CreateTaskAsync(DateTime start, RepeatType repeatType = RepeatType.Week, int every = 1)
    {
        var bc = BackendConfigurationPnDbContext!;
        var area = new Area { Type = AreaTypesEnum.Type1, CreatedByUserId = 1, UpdatedByUserId = 1 };
        await area.Create(bc);
        var property = new BcProperty { Name = $"RoundFields-{Guid.NewGuid()}", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await property.Create(bc);
        var areaRule = new AreaRule { AreaId = area.Id, PropertyId = property.Id, EformId = _formId,
            CreatedByUserId = 1, UpdatedByUserId = 1 };
        await areaRule.Create(bc);
        _planning = new Planning
        {
            Enabled = true, RepeatEvery = every, RepeatType = repeatType, StartDate = start,
            DayOfMonth = repeatType == RepeatType.Month ? start.Day : null,
            RelatedEFormId = _formId, Description = "Task", CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await _planning.Create(ItemsPlanningPnDbContext!);
        _task = new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id, PropertyId = property.Id, AreaId = area.Id, ItemPlanningId = _planning.Id,
            StartDate = start, Status = true, ComplianceEnabled = true, RepeatType = (int)repeatType,
            RepeatEvery = every, DayOfWeek = (int)start.DayOfWeek, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await _task.Create(bc);
    }

    /// <summary>Sets the field's frequency and replaces its history with the given versions (all of them in force from <see cref="LongAgo"/> when none are given).</summary>
    private async Task SetFrequencyAsync(int fieldId, FieldFrequencyUnit? unit, int? every,
        params (DateTime SavedAt, FieldFrequencyUnit? Unit, int? Every)[] versions)
    {
        var sdk = MicrotingDbContext!;
        await sdk.Fields.Where(x => x.Id == fieldId).ExecuteUpdateAsync(x => x
            .SetProperty(f => f.FrequencyUnit, unit).SetProperty(f => f.FrequencyEvery, every));
        await sdk.FieldVersions.Where(x => x.FieldId == fieldId).ExecuteDeleteAsync();
        if (versions.Length == 0) versions = [(LongAgo, unit, every)];
        var version = 1;
        foreach (var (savedAt, versionUnit, versionEvery) in versions)
        {
            sdk.FieldVersions.Add(new FieldVersion
            {
                FieldId = fieldId, CheckListId = _formId, Version = version++, WorkflowState = "created",
                CreatedAt = savedAt, UpdatedAt = savedAt, FrequencyUnit = versionUnit, FrequencyEvery = versionEvery
            });
        }

        await sdk.SaveChangesAsync();
    }

    private async Task<int> CreateCaseAsync(RowState state)
    {
        var sdkCase = new Case { CheckListId = _formId, Status = state == RowState.Completed ? 100 : 66 };
        await sdkCase.Create(MicrotingDbContext!);
        return sdkCase.Id;
    }

    /// <summary>A round's row and its case: live, or removed with a completed (100) or open case.</summary>
    private async Task<Compliance> AddRowAsync(DateTime deadline, RowState state, DateTime? originalDate = null,
        int[]? excluded = null)
    {
        var caseId = await CreateCaseAsync(state);
        if (excluded is { Length: > 0 }) await _core.CaseExcludeFields(caseId, excluded);
        var row = new Compliance
        {
            PlanningId = _planning.Id, PropertyId = _task.PropertyId, AreaId = _task.AreaId, ItemName = "Task",
            AreaName = "Area", Deadline = deadline, StartDate = deadline, OriginalDate = originalDate,
            MicrotingSdkCaseId = caseId, MicrotingSdkeFormId = _formId, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await using var bc = CreateFreshBackendConfigurationDbContext();
        await row.Create(bc);
        if (state != RowState.Live) await row.Delete(bc);
        return row;
    }

    private async Task AddExceptionAsync(DateTime originalDate, DateTime? newDate, bool deleted = false)
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        await new CalendarOccurrenceException
        {
            AreaRulePlanningId = _task.Id, OriginalDate = originalDate, NewDate = newDate, IsDeleted = deleted,
            CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(bc);
    }

    private Task<IReadOnlyCollection<int>> ExcludedOnAsync(DateTime originalDate) =>
        Service().GetExcludedFieldIds(_task, _formId, originalDate);

    private async Task<int?> FindRowIdAsync(DateTime originalDate) =>
        (await Service().FindRow(_task, _formId, originalDate))?.Id;

    private async Task<int[]> ExcludedAsync(int caseId) =>
        (await _core.CaseExcludedFieldsRead([caseId])).TryGetValue(caseId, out var ids) ? ids.ToArray() : [];

    private const string FormXml = """
        <?xml version='1.0' encoding='UTF-8'?>
        <Main>
          <Id>1</Id><Repeated>0</Repeated><Label>Kontrol</Label>
          <StartDate>2017-07-07</StartDate><EndDate>2117-07-07</EndDate><Language>da</Language>
          <MultiApproval>false</MultiApproval><FastNavigation>false</FastNavigation>
          <Review>false</Review><Summary>false</Summary><DisplayOrder>0</DisplayOrder>
          <ElementList><Element type='DataElement'>
            <Id>1</Id><Label>Kontrol</Label><Description><![CDATA[]]></Description>
            <DisplayOrder>0</DisplayOrder><ReviewEnabled>false</ReviewEnabled><ManualSync>false</ManualSync>
            <ExtraFieldsEnabled>false</ExtraFieldsEnabled><DoneButtonDisabled>false</DoneButtonDisabled>
            <ApprovalEnabled>false</ApprovalEnabled>
            <DataItemList>
              <DataItem type='Text'><Id>1</Id><Label>Ugentlig</Label><Description><![CDATA[]]></Description>
                <DisplayOrder>1</DisplayOrder><Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled>
                <Split>false</Split><Value/><ReadOnly>false</ReadOnly><Mandatory>false</Mandatory><Color>e8eaf6</Color></DataItem>
              <DataItem type='Text'><Id>2</Id><Label>Månedlig</Label><Description><![CDATA[]]></Description>
                <DisplayOrder>2</DisplayOrder><Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled>
                <Split>false</Split><Value/><ReadOnly>false</ReadOnly><Mandatory>false</Mandatory><Color>e8eaf6</Color></DataItem>
              <DataItem type='Text'><Id>3</Id><Label>Altid</Label><Description><![CDATA[]]></Description>
                <DisplayOrder>3</DisplayOrder><Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled>
                <Split>false</Split><Value/><ReadOnly>false</ReadOnly><Mandatory>false</Mandatory><Color>e8eaf6</Color></DataItem>
            </DataItemList>
          </Element></ElementList>
        </Main>
        """;

    /// <summary>Records every query sent; with <see cref="FailOn"/> set, a query naming that table fails.</summary>
    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];
        public string? FailOn { get; init; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            Record(command);
            return base.ReaderExecutingAsync(command, eventData, result, ct);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<object> result, CancellationToken ct = default)
        {
            Record(command);
            return base.ScalarExecutingAsync(command, eventData, result, ct);
        }

        private void Record(DbCommand command)
        {
            Commands.Add(command.CommandText);
            if (FailOn != null && command.CommandText.Contains(FailOn))
                throw new InvalidOperationException($"test: the database refuses to read {FailOn}");
        }
    }

    private sealed class CaptureLogger : ILogger<RoundFieldsService>
    {
        public List<LogLevel> Levels { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Levels.Add(logLevel);
            TestContext.Out.WriteLine($"[{logLevel}] {formatter(state, exception)} {exception}");
        }
    }
}
