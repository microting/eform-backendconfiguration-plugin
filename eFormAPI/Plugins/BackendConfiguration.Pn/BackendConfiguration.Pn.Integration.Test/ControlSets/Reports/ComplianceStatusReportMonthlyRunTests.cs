#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Data.Common;
using System.Globalization;
using System.Text;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.FileArchive;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The monthly update of saved control reports (p4s6): the reports due are claimed, each property's archive file is
/// brought up to the end of last month in place (or made, for a new year or a new property), and the report's next
/// run moves on only when every property is done. The times are passed in; the PDF is the fake's.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportMonthlyRunTests : ComplianceStatusReportTestBase
{
    /// <summary>1 April 2026, 03:00 Copenhagen (summer time): the April run is due.</summary>
    private static readonly DateTime April1 = new(2026, 4, 1, 1, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime EndOfFebruary = new(2026, 2, 28);
    private static readonly DateTime EndOfMarch = new(2026, 3, 31);

    private int _folderId;
    private int _danishId;

    [SetUp]
    public async Task SwitchOnAndSeedFolder()
    {
        await SwitchOnAsync();
        _folderId = await SeedArchiveFolderAsync("Kontrolrapporter");
        _danishId = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .SingleAsync();
        // The fixture's database outlives a test: no report of an earlier test is due in this one.
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlReports.ExecuteUpdateAsync(s => s.SetProperty(x => x.AutoUpdate, false));
    }

    private Task<int> RunAsync(DateTime utcNow) =>
        RequestAsync((IControlReportMonthlyRun x) => x.RunDueAsync(utcNow, CancellationToken.None));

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

    /// <summary>A second property without CHR, so its name is in its report's text.</summary>
    private async Task<int> SecondAsync(string name = "Østergården")
    {
        var id = await SeedPropertyAsync(name);
        await SetChrAsync(id, null);
        return id;
    }

    /// <summary>Takes a property out of the set's rollout, or puts it back.</summary>
    private async Task SetInRolloutAsync(int setId, int propertyId, bool inRollout)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rolloutIds = await db.ControlRollouts.Where(x => x.ControlSetId == setId).Select(x => x.Id).ToListAsync();
        await db.ControlRolloutProperties
            .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.PropertyId == propertyId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState,
                inRollout ? Constants.WorkflowStates.Created : Constants.WorkflowStates.Removed));
    }

    /// <summary>A saved report row as Save writes it (no file rows; see <see cref="SeedFileAsync"/>).</summary>
    private async Task<int> SeedReportAsync(int setId, DateTime? nextRunOn,
        ControlReportPeriodKind kind = ControlReportPeriodKind.YearToDate, int? year = null, int? languageId = null,
        int userId = 1, DateTime? claimedAt = null, int[]? propertyIds = null, DateTime? from = null,
        DateTime? to = null)
    {
        var defaults = new ControlReportSpecModel();
        var report = new ControlReport
        {
            ControlSetId = setId, Name = "Miljø årsrapport", ArchiveFolderId = _folderId,
            PropertyIdsJson = propertyIds == null ? null : System.Text.Json.JsonSerializer.Serialize(propertyIds),
            PeriodKind = kind, PeriodYear = year, PeriodFrom = from, PeriodTo = to, DateFormat = defaults.DateFormat,
            TableLayout = defaults.TableLayout, Orientation = defaults.Orientation, Content = defaults.Content,
            AutoUpdate = nextRunOn != null, NextRunOn = nextRunOn, ClaimedAt = claimedAt,
            LanguageId = languageId ?? _danishId, CreatedByUserId = userId, UpdatedByUserId = userId
        };
        await using var db = CreateFreshBackendConfigurationDbContext();
        await report.Create(db);
        return report.Id;
    }

    /// <summary>An archive file of the report for a property and year, as Save leaves it.</summary>
    private async Task<int> SeedFileAsync(int reportId, int propertyId, int year, DateTime lastCutOff,
        int updateCount = 0, DateTime? closedAt = null)
    {
        var fileId = await RequestAsync(async (IFileArchiver x) =>
            await x.ArchiveAsync(new MemoryStream(Encoding.UTF8.GetBytes(FakeControlReportPdfConverter.Magic + "gammel")),
                $"Kontrolrapport {propertyId} – {year}", "pdf", [propertyId], [], _folderId, lastCutOff,
                DocumentDateState.Approved, 1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        await new ControlReportFile
        {
            ControlReportId = reportId, PropertyId = propertyId, Year = year, FileId = fileId,
            UpdateCount = updateCount, LastCutOff = lastCutOff, ClosedAt = closedAt, CreatedByUserId = 1,
            UpdatedByUserId = 1
        }.Create(db);
        return fileId;
    }

    private async Task<ControlReport> ReportAsync(int id)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlReports.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private async Task<List<ControlReportFile>> RowsAsync(int reportId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlReportFiles.AsNoTracking().Where(x => x.ControlReportId == reportId)
            .OrderBy(x => x.PropertyId).ThenBy(x => x.Year).ToListAsync();
    }

    private async Task<(string? Text, int UploadedBy, DateTime? DocumentDate, int Version)> FileAsync(int fileId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var file = await db.Files.AsNoTracking().Include(x => x.UploadedData).SingleAsync(x => x.Id == fileId);
        await using var stored = (await Storage.GetAsync(FileArchiver.ObjectName(file.UploadedData.Checksum, "pdf")))!;
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy);
        return (FakeControlReportPdfConverter.Read(copy.ToArray()), file.UploadedData.UpdatedByUserId,
            file.DocumentDate, file.UploadedData.Version);
    }

    [Test]
    public async Task Run_ReplacesYearFile_KeepsFileId_CountsAndCutOff()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        var fileId = await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var report = await ReportAsync(reportId);
        var row = (await RowsAsync(reportId)).Single();
        var file = await FileAsync(fileId);
        Assert.Multiple(() =>
        {
            Assert.That((row.FileId, row.Year, row.UpdateCount, row.LastCutOff, row.ClosedAt),
                Is.EqualTo((fileId, 2026, 1, EndOfMarch, (DateTime?)null)), "the same file, counted once");
            Assert.That(file.Text, Does.Contain("CHR 12345").And.Contain("01.01.2026").And.Contain("31.03.2026"),
                "1 January to the end of March");
            Assert.That(file.DocumentDate, Is.EqualTo(EndOfMarch));
            Assert.That((report.NextRunOn, report.ClaimedAt, report.AutoUpdate),
                Is.EqualTo(((DateTime?)new DateTime(2026, 5, 1), (DateTime?)null, true)));
        });

        Assert.That(await RunAsync(April1.AddHours(5)), Is.Zero, "not due again before 1 May");
    }

    [Test]
    public async Task Run_NotYetDue_BeforeTwoInTheMorning()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);

        // 1 April 01:30 Copenhagen.
        Assert.That(await RunAsync(new DateTime(2026, 3, 31, 23, 30, 0, DateTimeKind.Utc)), Is.Zero);
        Assert.That(FakePdf.Converted, Is.Empty);
    }

    [Test]
    public async Task Run_TwoPodsAtOnce_OneRun()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);

        // Runner B starts while runner A holds the claim: A is inside its conversion.
        var b = -1;
        DateTime? claimedWhileB = null;
        FakePdf.BeforeNextReturn(async () =>
        {
            b = await RunAsync(April1);
            claimedWhileB = (await ReportAsync(reportId)).ClaimedAt;
        });
        var a = await RunAsync(April1);

        Assert.Multiple(async () =>
        {
            Assert.That((a, b), Is.EqualTo((1, 0)), "B finds the report claimed and leaves it");
            Assert.That(claimedWhileB, Is.Not.Null, "A still held the claim while B ran");
            Assert.That((await RowsAsync(reportId)).Single().UpdateCount, Is.EqualTo(1));
            Assert.That(FakePdf.Converted, Has.Count.EqualTo(1), "only A rendered");
            Assert.That((await ReportAsync(reportId)).NextRunOn, Is.EqualTo(new DateTime(2026, 5, 1)));
        });
    }

    [Test]
    public async Task Run_StaleClaimTakenOver_FirstRunnerStops_NoDoubleCount()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        var fileId = await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);

        // Runner A hangs in its conversion for over an hour; runner B takes over A's stale claim and finishes.
        var b = -1;
        FakePdf.BeforeNextReturn(async () => b = await RunAsync(April1.AddMinutes(61)));
        var a = await RunAsync(April1);

        var report = await ReportAsync(reportId);
        var row = (await RowsAsync(reportId)).Single();
        Assert.Multiple(() =>
        {
            Assert.That((a, b), Is.EqualTo((1, 1)), "both claimed in turn");
            Assert.That(FakePdf.Converted, Has.Count.EqualTo(2));
            Assert.That((row.UpdateCount, row.LastCutOff), Is.EqualTo((1, EndOfMarch)),
                "A's replace is a no-op: B already brought the file to this cut-off");
            Assert.That((report.NextRunOn, report.ClaimedAt),
                Is.EqualTo(((DateTime?)new DateTime(2026, 5, 1), (DateTime?)null)), "B's end; A touches nothing");
        });
        Assert.That((await FileAsync(fileId)).Version, Is.EqualTo(2), "one replace committed");
    }

    [Test]
    public async Task Run_January_ClosesOldYear_FebruaryOpensNewYear_CalendarYearRollsOn()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 1, 1), ControlReportPeriodKind.CalendarYear,
            2025);
        var oldFileId = await SeedFileAsync(reportId, PropertyId, 2025, new DateTime(2025, 11, 30));

        // 1 January 2026, 04:00 Copenhagen.
        Assert.That(await RunAsync(new DateTime(2026, 1, 1, 3, 0, 0, DateTimeKind.Utc)), Is.EqualTo(1));
        var january = await ReportAsync(reportId);
        var closed = (await RowsAsync(reportId)).Single();
        Assert.Multiple(() =>
        {
            Assert.That((closed.FileId, closed.UpdateCount, closed.LastCutOff),
                Is.EqualTo((oldFileId, 1, new DateTime(2025, 12, 31))), "the whole of 2025");
            Assert.That(closed.ClosedAt, Is.Not.Null, "the year is closed");
            Assert.That((january.NextRunOn, january.PeriodYear),
                Is.EqualTo(((DateTime?)new DateTime(2026, 2, 1), (int?)2025)), "no 2026 file in January");
        });

        Assert.That(await RunAsync(new DateTime(2026, 2, 1, 3, 0, 0, DateTimeKind.Utc)), Is.EqualTo(1));
        var february = await ReportAsync(reportId);
        var rows = await RowsAsync(reportId);
        var opened = rows.Single(x => x.Year == 2026);
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows.Single(x => x.Year == 2025).UpdateCount, Is.EqualTo(1), "the closed year is left alone");
            Assert.That((opened.UpdateCount, opened.LastCutOff, opened.ClosedAt),
                Is.EqualTo((0, new DateTime(2026, 1, 31), (DateTime?)null)));
            Assert.That(opened.FileId, Is.Not.EqualTo(oldFileId), "the new year's own archive file");
            Assert.That((february.NextRunOn, february.PeriodYear, february.AutoUpdate),
                Is.EqualTo(((DateTime?)new DateTime(2026, 3, 1), (int?)2026, true)), "the calendar year rolls on");
        });
        var newFile = await FileAsync(opened.FileId);
        Assert.That(newFile.Text, Does.Contain("01.01.2026").And.Contain("31.01.2026"));
        Assert.That(newFile.DocumentDate, Is.EqualTo(new DateTime(2026, 1, 31)));
    }

    /// <summary>A January run that never happened: the earlier year's open file is finished and closed first.</summary>
    [Test]
    public async Task Run_OpenFileOfEarlierYear_FinishedAndClosed()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 1, 1));
        var oldFileId = await SeedFileAsync(reportId, PropertyId, 2025, new DateTime(2025, 11, 30));

        Assert.That(await RunAsync(new DateTime(2026, 2, 1, 3, 0, 0, DateTimeKind.Utc)), Is.EqualTo(1));

        var rows = await RowsAsync(reportId);
        var old = rows.Single(x => x.Year == 2025);
        Assert.Multiple(() =>
        {
            Assert.That((old.FileId, old.UpdateCount, old.LastCutOff), Is.EqualTo((oldFileId, 1, new DateTime(2025, 12, 31))));
            Assert.That(old.ClosedAt, Is.Not.Null);
            Assert.That(rows.Single(x => x.Year == 2026).LastCutOff, Is.EqualTo(new DateTime(2026, 1, 31)));
        });
    }

    [Test]
    public async Task Run_FixedPeriods_NeverUpdate()
    {
        var setId = await SetForAsync();
        var free = await SeedReportAsync(setId, null, ControlReportPeriodKind.Free,
            from: new DateTime(2025, 1, 1), to: new DateTime(2025, 6, 30));
        var pastYear = await SeedReportAsync(setId, null, ControlReportPeriodKind.CalendarYear, 2024);
        await SeedFileAsync(free, PropertyId, 2025, new DateTime(2025, 6, 30));
        await SeedFileAsync(pastYear, PropertyId, 2024, new DateTime(2024, 12, 31));

        Assert.That(await RunAsync(April1), Is.Zero);

        Assert.That(FakePdf.Converted, Is.Empty);
        Assert.That((await RowsAsync(free)).Concat(await RowsAsync(pastYear)).Select(x => x.UpdateCount),
            Is.All.Zero);
    }

    [Test]
    public async Task Run_AsSavingUser_InSavedLanguageCulture()
    {
        var second = await SecondAsync();
        var setId = await SetForAsync(second);
        var english = await MicrotingDbContext!.Languages.AsNoTracking()
            .FirstAsync(x => x.LanguageCode!.StartsWith("en"));
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1), languageId: english.Id, userId: 7);
        var fileId = await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);
        // The second property never got a file (a save that failed part-way): the run makes it, as the saver.
        var before = (CultureInfo.CurrentCulture.Name, CultureInfo.CurrentUICulture.Name);

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var rows = await RowsAsync(reportId);
        var made = rows.Single(x => x.PropertyId == second);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var newFile = await db.Files.AsNoTracking().SingleAsync(x => x.Id == made.FileId);
        Assert.Multiple(async () =>
        {
            Assert.That((await FileAsync(fileId)).UploadedBy, Is.EqualTo(7), "the replace is written as the saver");
            Assert.That((newFile.CreatedByUserId, newFile.FolderId), Is.EqualTo((7, (int?)_folderId)));
            Assert.That((made.Year, made.UpdateCount, made.LastCutOff, made.CreatedByUserId),
                Is.EqualTo((2026, 0, EndOfMarch, 7)));
            Assert.That(FakePdf.UiCultures, Is.All.EqualTo(CultureInfo.GetCultureInfo(english.LanguageCode!).Name),
                "ruling R-7: the saved language");
            Assert.That(FakePdf.UiCultures, Has.Count.EqualTo(2));
            Assert.That((CultureInfo.CurrentCulture.Name, CultureInfo.CurrentUICulture.Name), Is.EqualTo(before),
                "restored");
        });
    }

    /// <summary>A save that failed before any file: the report row has auto-update and no file rows. The run makes them.</summary>
    [Test]
    public async Task Run_ReportWithoutFiles_ArchivesThem()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var row = (await RowsAsync(reportId)).Single();
        Assert.That((row.PropertyId, row.Year, row.UpdateCount, row.LastCutOff, row.ClosedAt),
            Is.EqualTo((PropertyId, 2026, 0, EndOfMarch, (DateTime?)null)));
        Assert.That((await ReportAsync(reportId)).NextRunOn, Is.EqualTo(new DateTime(2026, 5, 1)));
    }

    [Test]
    public async Task Run_OnePropertyFails_OthersReplaced_RetrySkipsDone()
    {
        var second = await SecondAsync();
        var setId = await SetForAsync(second);
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);
        await SeedFileAsync(reportId, second, 2026, EndOfFebruary);
        FakePdf.FailFor("Østergården");

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var afterFailure = await RowsAsync(reportId);
        var report = await ReportAsync(reportId);
        Assert.Multiple(() =>
        {
            Assert.That(afterFailure.Single(x => x.PropertyId == PropertyId).UpdateCount, Is.EqualTo(1));
            Assert.That(afterFailure.Single(x => x.PropertyId == second).UpdateCount, Is.Zero);
            Assert.That((report.NextRunOn, report.ClaimedAt),
                Is.EqualTo(((DateTime?)new DateTime(2026, 4, 1), (DateTime?)null)), "NextRunOn does not move");
        });

        FakePdf.Reset();
        Assert.That(await RunAsync(April1.AddHours(1)), Is.EqualTo(1), "the next tick");

        var retried = await RowsAsync(reportId);
        Assert.Multiple(async () =>
        {
            Assert.That(retried.Select(x => (x.UpdateCount, x.LastCutOff)), Is.All.EqualTo((1, EndOfMarch)),
                "the done property is not counted twice");
            Assert.That(FakePdf.Converted, Has.Count.EqualTo(1));
            Assert.That(FakePdf.Converted.Single(), Does.Contain("Østergården"), "only the failed property");
            Assert.That((await ReportAsync(reportId)).NextRunOn, Is.EqualTo(new DateTime(2026, 5, 1)));
        });
    }

    [Test]
    public async Task Run_PropertyLeftTheSet_FileClosedNotRendered()
    {
        var second = await SecondAsync();
        var setId = await SetForAsync(second);
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);
        var leftFileId = await SeedFileAsync(reportId, second, 2026, EndOfFebruary);
        await SetInRolloutAsync(setId, second, inRollout: false);

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var rows = await RowsAsync(reportId);
        var left = rows.Single(x => x.PropertyId == second);
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(left.ClosedAt, Is.Not.Null, "closed");
            Assert.That((left.UpdateCount, left.LastCutOff), Is.EqualTo((0, EndOfFebruary)), "not rendered");
            Assert.That(FakePdf.Converted.Any(x => x.Contains("Østergården")), Is.False);
            Assert.That(await db.Files.Where(x => x.Id == leftFileId).Select(x => x.WorkflowState).SingleAsync(),
                Is.EqualTo(Constants.WorkflowStates.Created), "never deleted");
            Assert.That(rows.Single(x => x.PropertyId == PropertyId).UpdateCount, Is.EqualTo(1), "the others update");
            Assert.That((await ReportAsync(reportId)).NextRunOn, Is.EqualTo(new DateTime(2026, 5, 1)));
        });
    }

    [Test]
    public async Task Run_PropertyBackInSameYear_RowReopened_SameFile()
    {
        var second = await SecondAsync();
        var setId = await SetForAsync(second);
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);
        var fileId = await SeedFileAsync(reportId, second, 2026, new DateTime(2026, 1, 31),
            closedAt: new DateTime(2026, 2, 1, 1, 0, 0, DateTimeKind.Utc));

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var rows = await RowsAsync(reportId);
        var back = rows.Single(x => x.PropertyId == second);
        Assert.Multiple(async () =>
        {
            Assert.That(rows, Has.Count.EqualTo(2), "no new row");
            Assert.That((back.FileId, back.ClosedAt, back.UpdateCount, back.LastCutOff),
                Is.EqualTo((fileId, (DateTime?)null, 1, EndOfMarch)), "reopened, the same file brought up to date");
            Assert.That((await FileAsync(fileId)).Text, Does.Contain("Østergården").And.Contain("31.03.2026"));
        });
    }

    /// <summary>The reopen is part of the replace's transaction: a failed render leaves the row closed as it was.</summary>
    [Test]
    public async Task Run_PropertyBackInSameYear_RenderFails_RowStaysClosed()
    {
        var second = await SecondAsync();
        var setId = await SetForAsync(second);
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);
        var closedAt = new DateTime(2026, 2, 1, 1, 0, 0, DateTimeKind.Utc);
        await SeedFileAsync(reportId, second, 2026, new DateTime(2026, 1, 31), closedAt: closedAt);
        FakePdf.FailFor("Østergården");

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var back = (await RowsAsync(reportId)).Single(x => x.PropertyId == second);
        Assert.Multiple(async () =>
        {
            Assert.That((back.ClosedAt, back.UpdateCount, back.LastCutOff),
                Is.EqualTo(((DateTime?)closedAt, 0, new DateTime(2026, 1, 31))), "untouched");
            Assert.That((await ReportAsync(reportId)).NextRunOn, Is.EqualTo(new DateTime(2026, 4, 1)),
                "the next tick retries it");
        });
    }

    [Test]
    public async Task Run_DeletedFileStops_ListShowsStopped()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        var fileId = await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.UploadedDatas.Where(x => x.FileId == fileId).ExecuteUpdateAsync(x =>
                x.SetProperty(u => u.WorkflowState, Constants.WorkflowStates.Removed));
            await db.Files.Where(x => x.Id == fileId).ExecuteUpdateAsync(x =>
                x.SetProperty(f => f.WorkflowState, Constants.WorkflowStates.Removed));
        }

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var report = await ReportAsync(reportId);
        Assert.That((report.AutoUpdate, report.NextRunOn, report.ClaimedAt),
            Is.EqualTo((false, (DateTime?)null, (DateTime?)null)), "stopped");
        Assert.That((await RowsAsync(reportId)).Single().UpdateCount, Is.Zero);

        var listed = (await RequestAsync((ISavedControlReportService x) => x.ListAsync(CancellationToken.None)))
            .Model.Single(x => x.Id == reportId);
        Assert.That((listed.Stopped, listed.StoppedText, listed.AutoUpdate),
            Is.EqualTo((true, (string?)"Opdateres ikke længere: filen er slettet", false)));
        Assert.That(await RunAsync(April1.AddMonths(1)), Is.Zero, "never again");
    }

    /// <summary>The stored bytes and object key of an archive file.</summary>
    private async Task<(byte[] Bytes, string? Checksum, int Version)> StoredAsync(int fileId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var file = await db.Files.AsNoTracking().Include(x => x.UploadedData).SingleAsync(x => x.Id == fileId);
        await using var stored = (await Storage.GetAsync(FileArchiver.ObjectName(file.UploadedData.Checksum, "pdf")))!;
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy);
        return (copy.ToArray(), file.UploadedData.Checksum, file.UploadedData.Version);
    }

    /// <summary>
    /// Final review I1: the saved area no longer holds the set's template (it was moved to another folder). The run
    /// does not render an empty report over the year file: the file row is untouched (file, count, cut-off), so the
    /// list never shows a date the PDF does not cover, and the report moves on to next month.
    /// </summary>
    [Test]
    public async Task Run_NoControlsLeftInArea_FileAndRowUnchanged()
    {
        var setId = await SetForAsync();
        int area, elsewhere, templateId;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var inArea = new ControlFolder { Name = "Tilsyn", SortOrder = 1, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await inArea.Create(db);
            var other = new ControlFolder { Name = "Andet", SortOrder = 2, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await other.Create(db);
            (area, elsewhere) = (inArea.Id, other.Id);
            templateId = await db.ControlSetTemplates.Where(x => x.ControlSetId == setId)
                .Select(x => x.ControlTemplateId).SingleAsync();
            await db.ControlTemplates.Where(x => x.Id == templateId)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.ControlFolderId, area));
        }

        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlReports.Where(x => x.Id == reportId)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.ControlFolderId, area));
            // The template leaves the saved area.
            await db.ControlTemplates.Where(x => x.Id == templateId)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.ControlFolderId, elsewhere));
        }

        var fileId = await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary, updateCount: 2);
        var before = await StoredAsync(fileId);

        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var after = await StoredAsync(fileId);
        var row = (await RowsAsync(reportId)).Single();
        var report = await ReportAsync(reportId);
        Assert.Multiple(() =>
        {
            Assert.That(FakePdf.Converted, Is.Empty, "nothing rendered");
            Assert.That(after.Bytes, Is.EqualTo(before.Bytes), "the year file's bytes are unchanged");
            Assert.That((after.Checksum, after.Version), Is.EqualTo((before.Checksum, before.Version)), "not replaced");
            Assert.That((row.FileId, row.UpdateCount, row.ClosedAt), Is.EqualTo((fileId, 2, (DateTime?)null)),
                "UpdateCount unchanged");
            Assert.That(row.LastCutOff, Is.EqualTo(EndOfFebruary), "LastCutOff unchanged: the PDF still ends there");
            Assert.That((report.NextRunOn, report.ClaimedAt, report.AutoUpdate),
                Is.EqualTo(((DateTime?)new DateTime(2026, 5, 1), (DateTime?)null, true)), "the run completes as usual");
        });
        Assert.That(await RunAsync(April1.AddHours(1)), Is.Zero, "not tried again this month");
    }

    /// <summary>Final review M1: "Slet" while the run is inside a property stops the run at the next refresh.</summary>
    [Test]
    public async Task Run_ReportDeletedMidRun_Stops()
    {
        var second = await SecondAsync();
        var setId = await SetForAsync(second);
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);
        await SeedFileAsync(reportId, second, 2026, EndOfFebruary);

        FakePdf.BeforeNextReturn(async () =>
        {
            var deleted = await RequestAsync((ISavedControlReportService x) =>
                x.DeleteAsync(reportId, CancellationToken.None));
            Assert.That(deleted.Success, Is.True, deleted.Message);
        });
        Assert.That(await RunAsync(April1), Is.EqualTo(1));

        var rows = await RowsAsync(reportId);
        var report = await ReportAsync(reportId);
        Assert.Multiple(() =>
        {
            Assert.That(FakePdf.Converted, Has.Count.EqualTo(1), "the property in progress finishes, no other starts");
            Assert.That(rows.Select(x => x.UpdateCount).Order(), Is.EqualTo(new[] { 0, 1 }));
            Assert.That(report.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
            Assert.That(report.NextRunOn, Is.EqualTo(new DateTime(2026, 4, 1)), "the run's end is not written");
        });
        Assert.That(await RunAsync(April1.AddHours(2)), Is.Zero, "a deleted report never runs again");
    }

    [Test]
    public async Task Run_SwitchOff_TouchesNothing()
    {
        var setId = await SetForAsync();
        var reportId = await SeedReportAsync(setId, new DateTime(2026, 4, 1));
        await SeedFileAsync(reportId, PropertyId, 2026, EndOfFebruary);
        await SwitchOffAsync();
        var commands = new CommandLog();

        var ran = await RequestAsync(async (IServiceProvider sp) =>
        {
            await using var db = new BackendConfigurationPnDbContext(
                new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                    .UseMySql(ConnectionStringFor("420_eform-backend-configuration-plugin"),
                        new MariaDbServerVersion(new Version(11, 2)), o => o.EnableRetryOnFailure())
                    .AddInterceptors(commands).Options);
            var run = ActivatorUtilities.CreateInstance<ControlReportMonthlyRun>(sp, db);
            return await run.RunDueAsync(April1, CancellationToken.None);
        });

        Assert.Multiple(async () =>
        {
            Assert.That(ran, Is.Zero);
            Assert.That(commands.Texts, Has.Count.EqualTo(1), string.Join("\n---\n", commands.Texts));
            Assert.That(commands.Texts.Single(), Does.Contain("PluginConfigurationValues"), "only the switch read");
            Assert.That(FakePdf.Converted, Is.Empty);
            var report = await ReportAsync(reportId);
            Assert.That((report.NextRunOn, report.ClaimedAt),
                Is.EqualTo(((DateTime?)new DateTime(2026, 4, 1), (DateTime?)null)));
            Assert.That((await RowsAsync(reportId)).Single().UpdateCount, Is.Zero);
        });
    }

    /// <summary>The text of every command a context sends.</summary>
    private sealed class CommandLog : DbCommandInterceptor
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _texts = new();

        public IReadOnlyList<string> Texts => _texts.ToList();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            _texts.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            _texts.Enqueue(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            _texts.Enqueue(command.CommandText);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
