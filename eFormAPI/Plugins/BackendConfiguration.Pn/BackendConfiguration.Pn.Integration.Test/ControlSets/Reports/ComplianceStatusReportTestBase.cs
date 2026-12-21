#nullable enable
// The folder is Reports/, the namespace is part 3's: NewTableGuard exempts exactly that namespace. The class names of
// the 4c fixtures start with ComplianceStatusReport, so PartFourTableGuard (prefix ComplianceStatus) and
// ControlReportsTableGuard (prefix ComplianceStatusReport) exempt them too.
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json;
using System.Text.Json.Serialization;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.FileArchive;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The tenant of the 4c fixtures (control reports per CHR and their monthly archive update):
/// <see cref="ComplianceStatusTestBase"/> plus done rounds with answers, label history with explicit times, and an
/// archive on local disk.
/// </summary>
public abstract class ComplianceStatusReportTestBase : ComplianceStatusTestBase
{
    private readonly string _archiveRoot =
        Path.Combine(Path.GetTempPath(), "control-reports-archive-" + Guid.NewGuid().ToString("N"));

    private IArchiveStorage? _storage;

    /// <summary>The archive's object store: a <see cref="LocalArchiveStorage"/> in a temp folder of this fixture.</summary>
    protected IArchiveStorage Storage => _storage ??= new LocalArchiveStorage(_archiveRoot);

    /// <summary>The 4c services as the plugin registers them (the report reader and what it reads through).</summary>
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<IControlRoundReader>(sp =>
            (BackendConfigurationComplianceReportService)sp.GetRequiredService<IBackendConfigurationComplianceReportService>());
        services.AddTransient<IControlScopeReader, ControlScopeReader>();
        services.AddTransient<IControlReportReader, ControlReportReader>();
    }

    /// <summary>The same moment, marked UTC: the tests name times in UTC.</summary>
    protected static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    [OneTimeTearDown]
    public void DeleteArchiveRoot()
    {
        if (Directory.Exists(_archiveRoot)) Directory.Delete(_archiveRoot, recursive: true);
    }

    /// <summary>
    /// A done round (<see cref="ComplianceStatusTestBase.SeedRoundAsync"/>) with answers: <paramref name="values"/>
    /// by field id, as the app stores them (an option key, "checked", "2.5"), one FieldValue row per field of the
    /// case. A <paramref name="comment"/> goes into the case's Custom envelope as CompleteEvent writes it.
    /// </summary>
    protected async Task<(int ComplianceId, int CaseId)> SeedAnsweredRoundAsync(int itemPlanningId, int propertyId,
        DateTime deadline, DateTime doneAt, int siteId, IReadOnlyDictionary<int, string> values,
        string? comment = null)
    {
        doneAt = Utc(doneAt);
        var round = await SeedRoundAsync(itemPlanningId, propertyId, deadline, done: true, doneAt, siteId);

        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var sdkCase = await sdk.Cases.SingleAsync(x => x.Id == round.CaseId);
        var workerId = await sdk.SiteWorkers.Where(x => x.SiteId == siteId
                                                        && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => (int?)x.WorkerId).FirstOrDefaultAsync();
        foreach (var (fieldId, value) in values)
        {
            var checkListId = await sdk.Fields.Where(x => x.Id == fieldId).Select(x => x.CheckListId).SingleAsync();
            var row = await sdk.FieldValues.FirstOrDefaultAsync(x => x.CaseId == round.CaseId && x.FieldId == fieldId);
            if (row == null)
            {
                row = new FieldValue
                {
                    CaseId = round.CaseId, FieldId = fieldId, CheckListId = checkListId, WorkerId = workerId,
                    Value = value, Date = doneAt, DoneAt = doneAt
                };
                await row.Create(sdk);
            }
            else
            {
                row.Value = value;
                row.Date = doneAt;
                row.DoneAt = doneAt;
                row.WorkerId = workerId;
                await row.Update(sdk);
            }
        }

        if (!string.IsNullOrEmpty(comment))
        {
            sdkCase.Custom = JsonSerializer.Serialize(new CommentEnvelope(new CommentBody(comment,
                new DateTimeOffset(doneAt, TimeSpan.Zero).ToUnixTimeSeconds())));
            await sdkCase.Update(sdk);
        }

        return round;
    }

    /// <summary>The shape <c>EventsGrpcService</c> serialises into <c>Case.Custom</c> for a comment without photos.</summary>
    private sealed record CommentEnvelope(
        [property: JsonPropertyName("event_comment")] CommentBody EventComment,
        [property: JsonPropertyName("event_photos")] List<object>? EventPhotos = null);

    private sealed record CommentBody(
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("ts_unix")] long TsUnix);

    /// <summary>
    /// A FieldTranslationVersion row with an explicit <paramref name="version"/> and UpdatedAt, as the SDK keeps a
    /// field label's history. It belongs to the field's translation in that language (made when there is none).
    /// </summary>
    protected async Task SeedLabelVersionAsync(int fieldId, int languageId, string text, int version,
        DateTime updatedAtUtc)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var translation = await sdk.FieldTranslations
            .FirstOrDefaultAsync(x => x.FieldId == fieldId && x.LanguageId == languageId);
        if (translation == null)
        {
            translation = new FieldTranslation { FieldId = fieldId, LanguageId = languageId, Text = text };
            await translation.Create(sdk);
        }

        updatedAtUtc = Utc(updatedAtUtc);
        sdk.FieldTranslationVersions.Add(new FieldTranslationVersion
        {
            FieldId = fieldId, LanguageId = languageId, Text = text, FieldTranslationId = translation.Id,
            Version = version, WorkflowState = Constants.WorkflowStates.Created, CreatedAt = updatedAtUtc,
            UpdatedAt = updatedAtUtc
        });
        await sdk.SaveChangesAsync();
    }

    /// <summary>A FieldOptionTranslationVersion row with an explicit Version and UpdatedAt (see <see cref="SeedLabelVersionAsync"/>).</summary>
    protected async Task SeedOptionLabelVersionAsync(int fieldOptionId, int languageId, string text, int version,
        DateTime updatedAtUtc)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var translation = await sdk.FieldOptionTranslations
            .FirstOrDefaultAsync(x => x.FieldOptionId == fieldOptionId && x.LanguageId == languageId);
        if (translation == null)
        {
            translation = new FieldOptionTranslation { FieldOptionId = fieldOptionId, LanguageId = languageId, Text = text };
            await translation.Create(sdk);
        }

        updatedAtUtc = Utc(updatedAtUtc);
        sdk.FieldOptionTranslationVersions.Add(new FieldOptionTranslationVersion
        {
            FieldOptionId = fieldOptionId, LanguageId = languageId, Text = text,
            FieldOptionTranslationId = translation.Id, Version = version,
            WorkflowState = Constants.WorkflowStates.Created, CreatedAt = updatedAtUtc, UpdatedAt = updatedAtUtc
        });
        await sdk.SaveChangesAsync();
    }

    /// <summary>A live, open archive folder (no read groups) at the top of the tree.</summary>
    protected async Task<int> SeedArchiveFolderAsync(string name)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await ArchiveTestData.FolderAsync(db, name)).Id;
    }
}
