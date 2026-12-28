namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using PlanningTag = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningTag;
using Compliance = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Compliance;

/// <summary>
/// A field removed from the form in the visual editor after rounds were answered keeps its column in the
/// compliance report (and so in the logbook and control report, which read the same projector) while
/// one of the reported cases has an answer in it, at its place among the other fields. Without an
/// answer in those cases it stays out. The same as reports v1/v2 (<see cref="ReportRemovedFieldTests"/>).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceReportRemovedFieldTests : FieldFrequencyTestBase
{
    private const string Removed = "Måleraflæsning";

    private Compliance _round1 = null!;
    private Compliance _round2 = null!;

    /// <summary>Two completed rounds; round 1 answers the field that is then removed, round 2 never does.</summary>
    private async Task TwoRoundsAsync(bool answerRemovedField)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(2));
        Assert.That(await CatchUpAsync(), Is.EqualTo(2));
        _round1 = await RoundAsync(Tue(1));
        _round2 = await RoundAsync(Tue(2));
        if (answerRemovedField)
        {
            await CompleteInAppAsync(_round1, ("Bemærkning", "Alt i orden"), (Removed, "7,2"),
                ("Initialer", "MM"));
        }
        else
        {
            await CompleteInAppAsync(_round1, ("Bemærkning", "Alt i orden"), ("Initialer", "MM"));
        }

        await CompleteInAppAsync(_round2, ("Utæt", "checked"), ("Initialer", "MM"));

        var field = await MicrotingDbContext!.Fields.SingleAsync(x => x.Id == Fields[Removed]);
        await field.Delete(MicrotingDbContext);
    }

    private async Task<ComplianceReportTemplateTableModel> RapportAsync()
    {
        var groups = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.EformColumns(ReportRequest("all")));
        Assert.That(groups.Success, Is.True, groups.Message);
        return groups.Model.SelectMany(x => x.Templates).Single();
    }

    private static void AssertEveryCellHasAColumn(ComplianceReportTemplateTableModel table)
    {
        var keys = table.Columns.Select(x => x.Key).ToHashSet();
        foreach (var @case in table.Cases)
        {
            Assert.That(@case.Cells.Keys.Where(x => !keys.Contains(x)), Is.Empty,
                $"case {@case.SdkCaseId} has a cell without a column");
        }
    }

    private static string Cell(ComplianceReportTemplateTableModel table, Compliance round, int fieldId) =>
        table.Cases.Single(x => x.SdkCaseId == round.MicrotingSdkCaseId).Cells
            .GetValueOrDefault(ComplianceReportEformProjector.CellKey(fieldId), "<none>");

    private async Task<ComplianceReportEformProjector> ProjectorAsync()
    {
        var core = await GetCore();
        var danish = await MicrotingDbContext!.Languages.SingleAsync(x => x.LanguageCode == "da");
        return new ComplianceReportEformProjector(core, MicrotingDbContext, danish, NullLogger.Instance);
    }

    [Test]
    public async Task EformColumns_RemovedFieldWithAnswer_KeepsItsColumnAndCell()
    {
        await TwoRoundsAsync(answerRemovedField: true);

        var table = await RapportAsync();

        Assert.That(table.Columns.Select(x => x.FieldId),
            Is.EqualTo(new[] { "Bemærkning", Removed, "Utæt", "Initialer" }.Select(x => Fields[x])),
            "the removed field's column, at its place by display index");
        var removedColumn = table.Columns.Single(x => x.FieldId == Fields[Removed]);
        var sibling = table.Columns.Single(x => x.FieldId == Fields["Bemærkning"]);
        Assert.That(removedColumn.Label, Is.EqualTo(sibling.Label.Replace("Bemærkning", Removed)),
            "the same label (and group prefix) as a live field");
        Assert.That(removedColumn.Key, Is.EqualTo(ComplianceReportEformProjector.CellKey(Fields[Removed])));
        Assert.That(removedColumn.FieldType, Is.EqualTo(Constants.FieldTypes.Number));
        Assert.That(Cell(table, _round1, Fields[Removed]), Is.EqualTo("7.2"));
        Assert.That(Cell(table, _round1, Fields["Bemærkning"]), Is.EqualTo("Alt i orden"));
        Assert.That(Cell(table, _round2, Fields[Removed]), Is.EqualTo("<none>"));
        Assert.That(Cell(table, _round2, Fields["Utæt"]), Is.EqualTo("checked"));
        AssertEveryCellHasAColumn(table);
    }

    [Test]
    public async Task EformColumns_RemovedFieldWithoutAnswer_HasNoColumn()
    {
        await TwoRoundsAsync(answerRemovedField: false);

        var table = await RapportAsync();

        Assert.That(table.Columns.Select(x => x.FieldId),
            Is.EqualTo(new[] { "Bemærkning", "Utæt", "Initialer" }.Select(x => Fields[x])));
        AssertEveryCellHasAColumn(table);
    }

    /// <summary>
    /// The SDK reads the children of a live field group whatever their state, so a removed child is among
    /// the form's fields already: it keeps its one column and gets no second one.
    /// </summary>
    [Test]
    public async Task EformColumns_RemovedChildOfLiveFieldGroup_HasOneColumn()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(2), RequiredField.InAGroup);
        Assert.That(await CatchUpAsync(), Is.EqualTo(2));
        _round1 = await RoundAsync(Tue(1));
        await CompleteInAppAsync(_round1, (Removed, "7,2"), ("Initialer", "MM"));
        var child = await MicrotingDbContext!.Fields.SingleAsync(x => x.Id == Fields["Initialer"]);
        Assert.That(child.ParentFieldId, Is.EqualTo(Fields["Underskrift"]));
        await child.Delete(MicrotingDbContext);

        var table = await RapportAsync();

        Assert.That(table.Columns.Count(x => x.FieldId == Fields["Initialer"]), Is.EqualTo(1),
            "one column for the child");
        Assert.That(Cell(table, _round1, Fields["Initialer"]), Is.EqualTo("MM"));
        Assert.That(Cell(table, _round1, Fields[Removed]), Is.EqualTo("7.2"));
        AssertEveryCellHasAColumn(table);
    }

    /// <summary>
    /// One form under two report headlines makes two tables of that form. The removed field's column
    /// belongs only to the table whose cases answered it, as in report v2.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task EformColumns_OneFormUnderTwoHeadlines_RemovedFieldOnlyInTheAnsweredTable(
        bool otherRoundLeavesItOut)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(1));
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        _round1 = await RoundAsync(Tue(1));
        await CompleteInAppAsync(_round1, (Removed, "7,2"), ("Initialer", "MM"));
        var otherHeadline = new PlanningTag { Name = "Spildevand", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await otherHeadline.Create(ItemsPlanningPnDbContext!);
        await CreateTaskOnTheFormAsync(Tue(2), Tue(2), otherHeadline.Id);
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        _round2 = await RoundAsync(Tue(2));
        if (otherRoundLeavesItOut)
        {
            // A frequency field: the other headline's round leaves it out, so it has "Ikke i denne runde"
            // there, which is no answer.
            await (await GetCore()).CaseExcludeFields(_round2.MicrotingSdkCaseId, [Fields[Removed]]);
        }

        await CompleteInAppAsync(_round2, ("Utæt", "checked"), ("Initialer", "MM"));
        var field = await MicrotingDbContext!.Fields.SingleAsync(x => x.Id == Fields[Removed]);
        await field.Delete(MicrotingDbContext);

        var groups = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.EformColumns(ReportRequest("all")));
        Assert.That(groups.Success, Is.True, groups.Message);
        var answered = groups.Model.Single(x => x.HeadlineTagId == HeadlineTagId).Templates.Single();
        var notAnswered = groups.Model.Single(x => x.HeadlineTagId == otherHeadline.Id).Templates.Single();
        Assert.That(answered.CheckListId, Is.EqualTo(FormId));
        Assert.That(notAnswered.CheckListId, Is.EqualTo(FormId), "one form, two tables");

        Assert.That(answered.Columns.Select(x => x.FieldId),
            Is.EqualTo(new[] { "Bemærkning", Removed, "Utæt", "Initialer" }.Select(x => Fields[x])));
        Assert.That(Cell(answered, _round1, Fields[Removed]), Is.EqualTo("7.2"));
        Assert.That(notAnswered.Columns.Select(x => x.FieldId),
            Is.EqualTo(new[] { "Bemærkning", "Utæt", "Initialer" }.Select(x => Fields[x])),
            "no empty column for the removed field in the table whose cases never answered it");
        AssertEveryCellHasAColumn(answered);
        AssertEveryCellHasAColumn(notAnswered);
    }

    /// <summary>
    /// The projector lives for one request and caches the form's schema; the removed field belongs only to
    /// a call whose cases answer it, and the cached base is never changed by such a call.
    /// </summary>
    [Test]
    public async Task ProjectAsync_SameFormTwoCaseSets_ColumnsFollowTheCases_BaseUnchanged()
    {
        await TwoRoundsAsync(answerRemovedField: true);
        var projector = await ProjectorAsync();
        var baseSchema = await projector.GetSchemaAsync(FormId);
        var baseColumns = baseSchema.Columns.Select(x => x.FieldId).ToList();
        Assert.That(baseColumns, Does.Not.Contain(Fields[Removed]), "the form itself has no removed field");

        var answered = await projector.ProjectAsync(FormId, [_round1.MicrotingSdkCaseId]);
        var notAnswered = await projector.ProjectAsync(FormId, [_round2.MicrotingSdkCaseId]);
        var answeredAgain = await projector.ProjectAsync(FormId, [_round1.MicrotingSdkCaseId]);

        Assert.That(answered.Schema.Columns.Select(x => x.FieldId), Does.Contain(Fields[Removed]));
        Assert.That(answered.Schema.FieldTypeById.ContainsKey(Fields[Removed]), Is.True);
        Assert.That(answered.CellsByCaseId[_round1.MicrotingSdkCaseId]
            [ComplianceReportEformProjector.CellKey(Fields[Removed])], Is.EqualTo("7.2"));
        Assert.That(notAnswered.Schema.Columns.Select(x => x.FieldId), Is.EqualTo(baseColumns));
        Assert.That(notAnswered.Schema.FieldTypeById.ContainsKey(Fields[Removed]), Is.False);
        Assert.That(answeredAgain.Schema.Columns.Select(x => x.FieldId),
            Is.EqualTo(answered.Schema.Columns.Select(x => x.FieldId)));
        Assert.That(baseSchema.Columns.Select(x => x.FieldId), Is.EqualTo(baseColumns), "base columns mutated");
        Assert.That(baseSchema.FieldTypeById.ContainsKey(Fields[Removed]), Is.False, "base types mutated");
        Assert.That(await projector.GetSchemaAsync(FormId), Is.SameAs(baseSchema), "the cached base");
    }

    /// <summary>
    /// A removed picture field gets no column (a picture never has one), but an uploaded image in it is
    /// still a reference of the case. The answer of a picture is the upload, not the Value.
    /// </summary>
    [Test]
    public async Task EformColumns_RemovedPictureFieldWithUpload_KeepsItsImage()
    {
        await TwoRoundsAsync(answerRemovedField: false);
        var sdk = MicrotingDbContext!;
        var page = await sdk.Fields.Where(x => x.Id == Fields["Bemærkning"]).Select(x => x.CheckListId!.Value)
            .SingleAsync();
        var pictureFieldId = await SeedPictureFieldAsync(page);
        var upload = new UploadedData
        {
            FileName = "foto.jpg", Checksum = "sum1", Extension = ".jpg", FileLocation = "/tmp/",
            WorkflowState = Constants.WorkflowStates.Created
        };
        await sdk.UploadedDatas.AddAsync(upload);
        await sdk.SaveChangesAsync();
        await sdk.FieldValues.AddAsync(new FieldValue
        {
            CaseId = _round1.MicrotingSdkCaseId, FieldId = pictureFieldId, CheckListId = page,
            UploadedDataId = upload.Id, Value = null, WorkflowState = Constants.WorkflowStates.Created
        });
        await sdk.SaveChangesAsync();
        var picture = await sdk.Fields.SingleAsync(x => x.Id == pictureFieldId);
        await picture.Delete(sdk);

        var table = await RapportAsync();

        Assert.That(table.Columns.Select(x => x.FieldId), Does.Not.Contain(pictureFieldId));
        var round1 = table.Cases.Single(x => x.SdkCaseId == _round1.MicrotingSdkCaseId);
        Assert.That(round1.Images.Select(x => x.UploadedDataId), Is.EqualTo(new[] { upload.Id }));
        Assert.That(round1.ImagesCount, Is.EqualTo(1));
        AssertEveryCellHasAColumn(table);

        var projection = await (await ProjectorAsync()).ProjectAsync(FormId, [_round1.MicrotingSdkCaseId]);
        Assert.That(projection.ImagesByCaseId[_round1.MicrotingSdkCaseId].Select(x => x.UploadedDataId),
            Is.EqualTo(new[] { upload.Id }));
    }

    private async Task<int> SeedPictureFieldAsync(int checkListId)
    {
        var sdk = MicrotingDbContext!;
        var type = await sdk.FieldTypes.FirstAsync(x => x.Type == Constants.FieldTypes.Picture);
        var danish = await sdk.Languages.SingleAsync(x => x.LanguageCode == "da");
        var field = new Field
        {
            CheckListId = checkListId, FieldTypeId = type.Id, Label = "Foto", Description = string.Empty,
            Color = "e8eaf6", DisplayIndex = 3, Dummy = 0, Mandatory = 0, ReadOnly = 0, Multi = 0, Selected = 0,
            Split = 0, GeolocationEnabled = 0, GeolocationForced = 0, GeolocationHidden = 0, StopOnSave = 0,
            IsNum = 0, BarcodeEnabled = 0, BarcodeType = string.Empty, QueryType = string.Empty, MaxLength = 0,
            DecimalCount = 0, EntityGroupId = 0, DefaultValue = "0", WorkflowState = Constants.WorkflowStates.Created
        };
        await sdk.Fields.AddAsync(field);
        await sdk.SaveChangesAsync();
        await sdk.FieldTranslations.AddAsync(new FieldTranslation
        {
            FieldId = field.Id, LanguageId = danish.Id, Text = "Foto", Description = string.Empty,
            DefaultValue = "0", WorkflowState = Constants.WorkflowStates.Created
        });
        await sdk.SaveChangesAsync();
        return field.Id;
    }
}
