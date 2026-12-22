#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Control reports saved to the archive (p4s6): one archive PDF per property through today's FileArchiver, the
/// report's rows, auto-update on and off, "stopped", and delete. The module switch is on; the PDF is the fake's.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportSavedTests : ComplianceStatusReportTestBase
{
    private int _folderId;

    /// <summary>The fixture's database outlives a test: what existed before this one, so a test sees only its own rows.</summary>
    private (int MaxReportId, int Reports, int ReportFiles, int Files) _before;

    [SetUp]
    public async Task SwitchOnAndSeedFolder()
    {
        await SwitchOnAsync();
        _folderId = await SeedArchiveFolderAsync("Kontrolrapporter");
        _before = await CountsAsync();
    }

    private async Task<(int MaxReportId, int Reports, int ReportFiles, int Files)> CountsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.ControlReports.MaxAsync(x => (int?)x.Id) ?? 0, await db.ControlReports.CountAsync(),
            await db.ControlReportFiles.CountAsync(), await db.Files.CountAsync());
    }

    private static DateTime RealToday => ComplianceFutureTaskGuard.TodayInCopenhagen(DateTime.UtcNow);

    private SaveControlReportModel SaveModel(int setId, bool autoUpdate = true, params int[] propertyIds) => new()
    {
        SetId = setId, PropertyIds = propertyIds.Length == 0 ? null : propertyIds.ToList(),
        PeriodKind = ControlReportPeriodKind.YearToDate, Name = "  Miljø årsrapport  ", ArchiveFolderId = _folderId,
        AutoUpdate = autoUpdate
    };

    /// <summary>One request to the saved-report service; <paramref name="utcNow"/> pins its clock.</summary>
    private Task<T> SavedAsync<T>(Func<ISavedControlReportService, Task<T>> call, DateTime? utcNow = null) =>
        RequestAsync(async (ISavedControlReportService x) =>
        {
            if (utcNow is { } now)
            {
                ((SavedControlReportService)x).UtcNow = () => now;
            }

            return await call(x);
        });

    private async Task<SavedControlReportModel> SaveAsync(SaveControlReportModel model, DateTime? utcNow = null)
    {
        var saved = await SavedAsync(x => x.SaveAsync(model, CancellationToken.None), utcNow);
        Assert.That(saved.Success, Is.True, saved.Message);
        return saved.Model;
    }

    /// <summary>The list, less the reports of earlier tests.</summary>
    private Task<List<SavedControlReportModel>> ListAsync() =>
        SavedAsync(async x => (await x.ListAsync(CancellationToken.None)).Model
            .Where(r => r.Id > _before.MaxReportId).ToList());

    /// <summary>The refusal's status and key, or (0, "") when the call was not refused.</summary>
    private static async Task<(int Status, string Key)> RefusedAsync(Func<Task> call)
    {
        try
        {
            await call();
            return (0, "");
        }
        catch (ComplianceRequestException e)
        {
            return (e.StatusCode, e.ErrorKeys.Single());
        }
    }

    private async Task SetChrAsync(int propertyId, string? chr)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.Properties.Where(x => x.Id == propertyId).ExecuteUpdateAsync(x => x.SetProperty(p => p.CHR, chr));
    }

    /// <summary>A set of one template rolled out to the tenant's property (CHR 12345) and to the given others.</summary>
    private async Task<int> SetForAsync(params int[] otherPropertyIds)
    {
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var template = await TemplateAsync("Vandsystem", new SeedField("Aflæst"));
        var setId = await SetWithAsync($"Miljø {Guid.NewGuid():N}", (template, ControlAppliesTo.Property));
        await CreateRolloutAsync(NewRollout(setId, group, [PropertyId, .. otherPropertyIds]));
        await SetChrAsync(PropertyId, "12345");
        return setId;
    }

    [Test]
    public async Task Save_ArchivesOnePdfPerProperty_RowsWithFileIds_NextRunOnFirstOfNextMonth()
    {
        var second = await SeedPropertyAsync("Nabogården");
        await SetChrAsync(second, null);
        var setId = await SetForAsync(second);
        var today = RealToday;

        var saved = await SaveAsync(SaveModel(setId));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var report = await db.ControlReports.AsNoTracking().SingleAsync(x => x.Id == saved.Id);
        var danishId = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .SingleAsync();
        var rows = await db.ControlReportFiles.AsNoTracking().Where(x => x.ControlReportId == report.Id)
            .ToListAsync();
        var fileIds = rows.Select(x => x.FileId).ToList();
        var files = await db.Files.AsNoTracking().Include(x => x.PropertyFiles).Include(x => x.UploadedData)
            .Where(x => fileIds.Contains(x.Id)).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That((report.Name, report.ControlSetId, report.ArchiveFolderId, report.AutoUpdate),
                Is.EqualTo(("Miljø årsrapport", setId, _folderId, true)), "the name is trimmed");
            Assert.That(report.NextRunOn, Is.EqualTo(new DateTime(today.Year, today.Month, 1).AddMonths(1)));
            Assert.That((report.LanguageId, report.CreatedByUserId), Is.EqualTo((danishId, 1)));
            Assert.That(report.PropertyIdsJson, Is.Null, "all properties");
            Assert.That(report.ExcludedTemplateIdsJson, Is.Null);
            Assert.That(report.PeriodKind, Is.EqualTo(ControlReportPeriodKind.YearToDate));

            Assert.That(rows.Select(x => x.PropertyId), Is.EquivalentTo(new[] { PropertyId, second }));
            Assert.That(rows.Select(x => (x.Year, x.UpdateCount, x.LastCutOff, x.ClosedAt)), Is.All.EqualTo(
                (today.Year, 0, ControlReportPeriods.CutOff(today), (DateTime?)null)),
                "LastCutOff: the end of last month, which the next run updates from");
            Assert.That(FakePdf.Converted, Has.Count.EqualTo(2), "one PDF per property");

            foreach (var row in rows)
            {
                var file = files.Single(x => x.Id == row.FileId);
                Assert.That(file.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
                Assert.That(file.FolderId, Is.EqualTo(_folderId));
                Assert.That(file.DocumentDate, Is.EqualTo(today), "the period's end: today");
                Assert.That(file.DocumentDateState, Is.EqualTo(DocumentDateState.Approved));
                Assert.That(file.PropertyFiles.Select(x => x.PropertyId), Is.EqualTo(new[] { row.PropertyId }));
                Assert.That(file.UploadedData.Extension, Is.EqualTo("pdf"));
                Assert.That(file.CreatedByUserId, Is.EqualTo(1));
            }

            Assert.That(files.Single(x => x.Id == rows.Single(r => r.PropertyId == PropertyId).FileId).FileName,
                Does.StartWith("Kontrolrapport ").And.EndWith($" – CHR 12345 – {today.Year}"));
            Assert.That(files.Single(x => x.Id == rows.Single(r => r.PropertyId == second).FileId).FileName,
                Does.EndWith($" – Nabogården – {today.Year}"));

            // The answer is the list's entry.
            Assert.That((saved.Name, saved.ArchiveFolderId, saved.ArchiveFolderName, saved.PeriodText),
                Is.EqualTo(("Miljø årsrapport", _folderId, "Kontrolrapporter", "År til dato")));
            Assert.That((saved.AutoUpdate, saved.NextRunOn, saved.Stopped, saved.StoppedText),
                Is.EqualTo((true, report.NextRunOn, false, (string?)null)));
            Assert.That(saved.Files.Select(x => (x.PropertyName, x.Chr, x.FileId, x.Deleted, x.Closed)),
                Is.EqualTo(new[]
                {
                    ("Nabogården", (string?)null, rows.Single(r => r.PropertyId == second).FileId, false, false),
                    (PropertyName(), "12345", rows.Single(r => r.PropertyId == PropertyId).FileId, false, false)
                }.OrderBy(x => x.Item1, StringComparer.CurrentCultureIgnoreCase)));
        });
    }

    private string PropertyName() =>
        BackendConfigurationPnDbContext!.Properties.AsNoTracking().Where(x => x.Id == PropertyId).Select(x => x.Name)
            .Single();

    /// <summary>Saved on the last day of a month: that month is left for the next run, so LastCutOff is the month before.</summary>
    [Test]
    public async Task Save_OnLastDayOfMonth_LastCutOffIsPreviousMonthEnd()
    {
        var setId = await SetForAsync();
        // The last day of the month before this one: a past day, so it is valid whatever day the test runs.
        var lastDay = ControlReportPeriods.CutOff(RealToday);
        var noonUtc = DateTime.SpecifyKind(lastDay.AddHours(10), DateTimeKind.Utc);

        var saved = await SaveAsync(SaveModel(setId), noonUtc);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var row = await db.ControlReportFiles.AsNoTracking().SingleAsync(x => x.ControlReportId == saved.Id);
        var file = await db.Files.AsNoTracking().SingleAsync(x => x.Id == row.FileId);
        Assert.Multiple(() =>
        {
            Assert.That(row.LastCutOff, Is.EqualTo(ControlReportPeriods.CutOff(lastDay)));
            Assert.That(row.LastCutOff, Is.EqualTo(new DateTime(lastDay.Year, lastDay.Month, 1).AddDays(-1)));
            Assert.That(row.Year, Is.EqualTo(lastDay.Year));
            Assert.That(file.DocumentDate, Is.EqualTo(lastDay), "the file covers up to the save day");
            Assert.That(saved.NextRunOn, Is.EqualTo(lastDay.AddDays(1)), "the 1st of the next month");
        });
    }

    /// <summary>Ruling R-9: only the interactive render is capped at 50 properties.</summary>
    [Test]
    public async Task Save_AllPropertiesOver50_Allowed()
    {
        var others = new List<int>();
        for (var i = 1; i <= 50; i++)
        {
            others.Add(await SeedPropertyAsync($"Gård {i:00}"));
        }

        var setId = await SetForAsync(others.ToArray());

        var saved = await SaveAsync(SaveModel(setId, autoUpdate: false));

        Assert.That(saved.Files, Has.Count.EqualTo(51));
        Assert.That(FakePdf.Converted, Has.Count.EqualTo(51));
        Assert.That(saved.NextRunOn, Is.Null, "no auto-update");
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.Files.CountAsync(x => x.FolderId == _folderId
                                                   && x.WorkflowState != Constants.WorkflowStates.Removed),
            Is.EqualTo(51));
    }

    [Test]
    public async Task Save_AutoUpdateOnFreePeriod_Refused()
    {
        var setId = await SetForAsync();
        var model = SaveModel(setId);
        model.PeriodKind = ControlReportPeriodKind.Free;
        model.PeriodFrom = new DateTime(2025, 1, 1);
        model.PeriodTo = new DateTime(2025, 6, 30);

        var refused = await RefusedAsync(() => SavedAsync(x => x.SaveAsync(model, CancellationToken.None)));

        Assert.That(refused, Is.EqualTo((400, ControlReportErrors.AutoUpdateNotAllowed)));
        await AssertNothingSavedAsync();

        // A past calendar year is a fixed period too; the same Free period without auto-update is saved.
        model.PeriodKind = ControlReportPeriodKind.CalendarYear;
        model.PeriodYear = RealToday.Year - 1;
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SaveAsync(model, CancellationToken.None))),
            Is.EqualTo((400, ControlReportErrors.AutoUpdateNotAllowed)));
        model.PeriodKind = ControlReportPeriodKind.Free;
        model.AutoUpdate = false;
        var saved = await SaveAsync(model);
        Assert.That((saved.PeriodText, saved.NextRunOn), Is.EqualTo(("01.01.2025 – 30.06.2025", (DateTime?)null)));
    }

    [Test]
    public async Task Save_FolderNotWritable_Refused()
    {
        var setId = await SetForAsync();
        int restricted;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            restricted = (await ArchiveTestData.FolderAsync(db, "Ledelse", null, 991)).Id;
        }

        ArchiveCaller = ArchiveTestData.User(992);
        var model = SaveModel(setId);
        model.ArchiveFolderId = restricted;
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SaveAsync(model, CancellationToken.None))),
            Is.EqualTo((400, ControlReportErrors.FolderNotFound)), "a folder the caller cannot read");

        model.ArchiveFolderId = restricted + 10000;
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SaveAsync(model, CancellationToken.None))),
            Is.EqualTo((400, ControlReportErrors.FolderNotFound)), "a folder that does not exist");
        await AssertNothingSavedAsync();
    }

    [Test]
    public async Task Save_NameAndSpec_Validated()
    {
        var setId = await SetForAsync();
        var model = SaveModel(setId);
        model.Name = "   ";
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SaveAsync(model, CancellationToken.None))),
            Is.EqualTo((400, ControlReportErrors.NameInvalid)));
        model.Name = new string('a', 251);
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SaveAsync(model, CancellationToken.None))),
            Is.EqualTo((400, ControlReportErrors.NameInvalid)));
        model.Name = "Rapport";
        model.SetId = setId + 10000;
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SaveAsync(model, CancellationToken.None))),
            Is.EqualTo((404, ControlReportErrors.SetNotFound)), "Task 5's validation runs");
        await AssertNothingSavedAsync();
    }

    [Test]
    public async Task Save_RenderFails_KeepsWhatWasArchived()
    {
        var second = await SeedPropertyAsync("Østergården");
        await SetChrAsync(second, null);
        var setId = await SetForAsync(second);
        FakePdf.FailFor("Østergården");

        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SaveAsync(SaveModel(setId), CancellationToken.None))),
            Is.EqualTo((400, ControlReportErrors.RenderFailed)));

        var list = await ListAsync();
        Assert.That(list.Single().Files.Select(x => x.Chr), Is.EqualTo(new[] { "12345" }),
            "the file archived before the failure stays and is listed");
    }

    private async Task AssertNothingSavedAsync()
    {
        Assert.That(await CountsAsync(), Is.EqualTo(_before), "no report, file row or archive file");
        Assert.That(FakePdf.Converted, Is.Empty);
    }

    [Test]
    public async Task SetAutoUpdate_StoppedReport_Refused_ListShowsStopped()
    {
        var setId = await SetForAsync();
        var saved = await SaveAsync(SaveModel(setId, autoUpdate: false));
        var today = RealToday;

        // Off and on again while the file is there.
        var on = await SavedAsync(x => x.SetAutoUpdateAsync(saved.Id, true, CancellationToken.None));
        Assert.That(on.Success, Is.True, on.Message);
        Assert.That((await ListAsync()).Single().NextRunOn,
            Is.EqualTo(new DateTime(today.Year, today.Month, 1).AddMonths(1)));
        var off = await SavedAsync(x => x.SetAutoUpdateAsync(saved.Id, false, CancellationToken.None));
        Assert.That(off.Success, Is.True, off.Message);
        var listed = (await ListAsync()).Single();
        Assert.That((listed.AutoUpdate, listed.NextRunOn, listed.Stopped), Is.EqualTo((false, (DateTime?)null, false)));

        // Someone deletes the archive file.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var fileId = saved.Files.Single().FileId;
            await db.UploadedDatas.Where(x => x.FileId == fileId).ExecuteUpdateAsync(x =>
                x.SetProperty(u => u.WorkflowState, Constants.WorkflowStates.Removed));
            await db.Files.Where(x => x.Id == fileId).ExecuteUpdateAsync(x =>
                x.SetProperty(f => f.WorkflowState, Constants.WorkflowStates.Removed));
        }

        var stopped = (await ListAsync()).Single();
        Assert.Multiple(() =>
        {
            Assert.That(stopped.Stopped, Is.True);
            Assert.That(stopped.StoppedText, Is.EqualTo("Opdateres ikke længere: filen er slettet"));
            Assert.That(stopped.Files.Single().Deleted, Is.True);
        });
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SetAutoUpdateAsync(saved.Id, true,
            CancellationToken.None))), Is.EqualTo((409, ControlReportErrors.Stopped)));
        Assert.That((await ListAsync()).Single().AutoUpdate, Is.False, "refused, unchanged");

        // A saved report that does not exist.
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SetAutoUpdateAsync(saved.Id + 10000, false,
            CancellationToken.None))), Is.EqualTo((404, ControlReportErrors.ReportNotFound)));
    }

    /// <summary>
    /// Final review M2: this month's run failed on the 1st (NextRunOn still this month); off and on again in the same
    /// month keeps it due instead of moving it a month on.
    /// </summary>
    [Test]
    public async Task SetAutoUpdate_OffAndOnInSameMonth_KeepsPendingRun()
    {
        var setId = await SetForAsync();
        var saved = await SaveAsync(SaveModel(setId));
        var today = RealToday;
        var thisMonth = new DateTime(today.Year, today.Month, 1);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlReports.Where(x => x.Id == saved.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.NextRunOn, thisMonth));
        }

        var off = await SavedAsync(x => x.SetAutoUpdateAsync(saved.Id, false, CancellationToken.None));
        Assert.That(off.Success, Is.True, off.Message);
        Assert.That((await ListAsync()).Single().NextRunOn, Is.Null, "the list shows no next update while off");
        var on = await SavedAsync(x => x.SetAutoUpdateAsync(saved.Id, true, CancellationToken.None));
        Assert.That(on.Success, Is.True, on.Message);

        await using var check = CreateFreshBackendConfigurationDbContext();
        var report = await check.ControlReports.AsNoTracking().SingleAsync(x => x.Id == saved.Id);
        Assert.That((report.AutoUpdate, report.NextRunOn), Is.EqualTo((true, (DateTime?)thisMonth)),
            "this month's pending run is still due");
        Assert.That((await ListAsync()).Single().NextRunOn, Is.EqualTo(thisMonth));
    }

    /// <summary>
    /// Final review I2: a save cut short leaves fewer files than in-scope properties, and the list says so with the
    /// counts from the same scope the monthly run reads.
    /// </summary>
    [Test]
    public async Task List_FewerFilesThanProperties_ArchivedOfExpected()
    {
        var second = await SeedPropertyAsync("Østergården");
        await SetChrAsync(second, null);
        var setId = await SetForAsync(second);
        var whole = await SaveAsync(SaveModel(setId));
        var one = await SaveAsync(SaveModel(setId, true, PropertyId));
        FakePdf.FailFor("Østergården");
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SaveAsync(SaveModel(setId), CancellationToken.None))),
            Is.EqualTo((400, ControlReportErrors.RenderFailed)));

        var listed = (await ListAsync()).ToDictionary(x => x.Id);
        var cut = listed.Values.Single(x => x.Id != whole.Id && x.Id != one.Id);
        Assert.Multiple(() =>
        {
            Assert.That((whole.ExpectedFiles, whole.ArchivedFiles), Is.EqualTo((2, 2)), "save's answer");
            Assert.That((listed[whole.Id].ExpectedFiles, listed[whole.Id].ArchivedFiles), Is.EqualTo((2, 2)));
            Assert.That((listed[one.Id].ExpectedFiles, listed[one.Id].ArchivedFiles), Is.EqualTo((1, 1)),
                "a chosen property only");
            Assert.That((cut.ExpectedFiles, cut.ArchivedFiles), Is.EqualTo((2, cut.Files.Count)));
            Assert.That(cut.ArchivedFiles, Is.LessThan(cut.ExpectedFiles), "the cut-short save shows its gap");
        });
    }

    [Test]
    public async Task SetAutoUpdate_FixedPeriod_Refused()
    {
        var setId = await SetForAsync();
        var model = SaveModel(setId, autoUpdate: false);
        model.PeriodKind = ControlReportPeriodKind.CalendarYear;
        model.PeriodYear = RealToday.Year - 1;
        var saved = await SaveAsync(model);

        Assert.That(await RefusedAsync(() => SavedAsync(x => x.SetAutoUpdateAsync(saved.Id, true,
            CancellationToken.None))), Is.EqualTo((409, ControlReportErrors.AutoUpdateNotAllowed)));
        Assert.That(saved.PeriodText, Is.EqualTo($"Kalenderår {RealToday.Year - 1}"));
    }

    /// <summary>
    /// Task 9 ruling: the list's MayAutoUpdate is true exactly when PUT auto-update {on: true} is accepted. Each report
    /// is listed first, then switched on; the answer must agree with the flag.
    /// </summary>
    [Test]
    public async Task List_MayAutoUpdate_IsTrueExactlyWhenTurningOnIsAccepted()
    {
        var setId = await SetForAsync();
        var yearToDate = await SaveAsync(SaveModel(setId, autoUpdate: false));
        var thisYearModel = SaveModel(setId, autoUpdate: false);
        thisYearModel.PeriodKind = ControlReportPeriodKind.CalendarYear;
        thisYearModel.PeriodYear = RealToday.Year;
        var thisYear = await SaveAsync(thisYearModel);
        var lastYearModel = SaveModel(setId, autoUpdate: false);
        lastYearModel.PeriodKind = ControlReportPeriodKind.CalendarYear;
        lastYearModel.PeriodYear = RealToday.Year - 1;
        var lastYear = await SaveAsync(lastYearModel);
        var stoppedReport = await SaveAsync(SaveModel(setId, autoUpdate: false));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var fileId = stoppedReport.Files.Single().FileId;
            await db.Files.Where(x => x.Id == fileId).ExecuteUpdateAsync(x =>
                x.SetProperty(f => f.WorkflowState, Constants.WorkflowStates.Removed));
        }

        // The answer of save is the list's model too.
        Assert.That((yearToDate.MayAutoUpdate, lastYear.MayAutoUpdate), Is.EqualTo((true, false)));

        var listed = (await ListAsync()).ToDictionary(x => x.Id);
        var expected = new[]
        {
            (yearToDate.Id, true, 0, ""),
            (thisYear.Id, true, 0, ""),
            (lastYear.Id, false, 409, ControlReportErrors.AutoUpdateNotAllowed),
            (stoppedReport.Id, false, 409, ControlReportErrors.Stopped)
        };
        foreach (var (id, may, status, key) in expected)
        {
            Assert.That(listed[id].MayAutoUpdate, Is.EqualTo(may), $"report {id}");
            Assert.That(await RefusedAsync(async () =>
            {
                var on = await SavedAsync(x => x.SetAutoUpdateAsync(id, true, CancellationToken.None));
                Assert.That(on.Success, Is.True, on.Message);
            }), Is.EqualTo((status, key)), $"report {id}");
        }

        // Switched on, the two that may update still may (the flag does not depend on the current state).
        var after = (await ListAsync()).ToDictionary(x => x.Id);
        Assert.That((after[yearToDate.Id].AutoUpdate, after[yearToDate.Id].MayAutoUpdate), Is.EqualTo((true, true)));
        Assert.That((after[lastYear.Id].AutoUpdate, after[lastYear.Id].MayAutoUpdate), Is.EqualTo((false, false)));
    }

    [Test]
    public async Task Delete_KeepsArchiveFiles()
    {
        var setId = await SetForAsync();
        var first = await SaveAsync(SaveModel(setId));
        var second = await SaveAsync(SaveModel(setId, autoUpdate: false));
        Assert.That((await ListAsync()).Select(x => x.Id), Is.EqualTo(new[] { second.Id, first.Id }), "newest first");

        var deleted = await SavedAsync(x => x.DeleteAsync(first.Id, CancellationToken.None));

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That((await ListAsync()).Select(x => x.Id), Is.EqualTo(new[] { second.Id }));
        var fileId = first.Files.Single().FileId;
        await using var db = CreateFreshBackendConfigurationDbContext();
        {
            Assert.That(await db.ControlReports.Where(x => x.Id == first.Id).Select(x => x.WorkflowState).SingleAsync(),
                Is.EqualTo(Constants.WorkflowStates.Removed));
            Assert.That(await db.ControlReportFiles.Where(x => x.ControlReportId == first.Id)
                .Select(x => x.WorkflowState).SingleAsync(), Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(await db.Files.Where(x => x.Id == fileId).Select(x => x.WorkflowState).SingleAsync(),
                Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(await db.UploadedDatas.Where(x => x.FileId == fileId).Select(x => x.WorkflowState)
                .SingleAsync(), Is.EqualTo(Constants.WorkflowStates.Created));
        }
        Assert.That(await RefusedAsync(() => SavedAsync(x => x.DeleteAsync(first.Id, CancellationToken.None))),
            Is.EqualTo((404, ControlReportErrors.ReportNotFound)), "deleted once");
    }

    /// <summary>The module off: every saved-report call answers 404 and writes nothing.</summary>
    [Test]
    public async Task EverySavedCall_Answers404_WhileOff()
    {
        var setId = await SetForAsync();
        await SwitchOffAsync();
        var calls = new Func<ISavedControlReportService, Task>[]
        {
            x => x.ListAsync(CancellationToken.None),
            x => x.SaveAsync(SaveModel(setId), CancellationToken.None),
            x => x.SetAutoUpdateAsync(1, true, CancellationToken.None),
            x => x.DeleteAsync(1, CancellationToken.None)
        };
        foreach (var call in calls)
        {
            Assert.That(await RefusedAsync(() => SavedAsync(async x =>
            {
                await call(x);
                return 0;
            })), Is.EqualTo((404, ComplianceRolloutErrors.ModuleOff)));
        }

        await AssertNothingSavedAsync();
    }
}
