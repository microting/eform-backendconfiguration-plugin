#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers.Import;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationLocalizationService;
using ChemicalReporting;
using ComplianceTemplates;
using InboundMail;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere" › "Importér medarbejdere" (N6, spec
/// 2026-12-26-compliance-worker-import-n6-design.md). The dry run parses and checks the file and writes nothing. The
/// commit checks the same file again and creates every row that is still Klar through R9's Opret
/// (<see cref="ComplianceWorkersService.CreateAsync"/>, which assigns through R13's shared assign service). No SMS (X4).
/// Stateless: the client posts the file to both calls.
/// </summary>
public sealed class ComplianceWorkerImportService(
    ComplianceWorkersService workers,
    BackendConfigurationPnDbContext db,
    IEFormCoreService coreHelper,
    IBackendConfigurationLocalizationService localization,
    ILogger<ComplianceWorkerImportService> logger)
{
    /// <summary>One commit at a time per tenant database, so two commits of one file cannot both create a worker.</summary>
    internal const string LockName = "compliance-worker-import";

    public const string TemplateName = "medarbejdere-skabelon";

    private const string Removed = Constants.WorkflowStates.Removed;
    private const string DefaultRoleKey = "employee";
    private const string ImportKeyPrefix = "ComplianceWorkerImport";

    public async Task<OperationDataResult<WorkerImportPreviewModel>> DryRunAsync(string? fileName, byte[] content,
        CancellationToken ct = default)
    {
        var parsed = Parse(fileName, content, out var refusal);
        if (parsed == null)
        {
            return new OperationDataResult<WorkerImportPreviewModel>(false, refusal);
        }

        var checkedRows = WorkerImportRules.Check(parsed, await LookupAsync(ct).ConfigureAwait(false));
        return new OperationDataResult<WorkerImportPreviewModel>(true, new WorkerImportPreviewModel
        {
            FileName = fileName ?? "",
            Rows = checkedRows.Select(Preview).ToList()
        });
    }

    public async Task<OperationDataResult<WorkerImportResultModel>> CommitAsync(string? fileName, byte[] content)
    {
        var parsed = Parse(fileName, content, out var refusal);
        if (parsed == null)
        {
            return new OperationDataResult<WorkerImportResultModel>(false, refusal);
        }

        return await InboxNamedLock.RunAsync(db, LockName, async () =>
            {
                // Not the request's token: a closed browser must not stop a row between its SDK site and its profile.
                var checkedRows = WorkerImportRules.Check(parsed, await LookupAsync(CancellationToken.None)
                    .ConfigureAwait(false));
                var results = new List<WorkerImportRowResultModel>();
                foreach (var row in checkedRows)
                {
                    results.Add(row.Status == WorkerImportStatuses.Ok
                        ? await CreateAsync(row).ConfigureAwait(false)
                        : Result(row, WorkerImportOutcomes.Skipped, null, Issues(row).FirstOrDefault()?.Message));
                }

                return new OperationDataResult<WorkerImportResultModel>(true, new WorkerImportResultModel
                {
                    ImportedCount = results.Count(x => x.Outcome == WorkerImportOutcomes.Imported),
                    Results = results
                });
            },
            () => throw ComplianceRequestException.Conflict(ComplianceWorkerErrors.Busy), logger).ConfigureAwait(false);
    }

    /// <summary>"Hent skabelon": the 12 headers and two example rows that are Fejl as they stand ("Navn på ejendom").</summary>
    public static (byte[] Content, string ContentType, string FileName) Template(string? format)
    {
        var headers = WorkerImportColumns.AllHeaders;
        IReadOnlyList<object>[] rows =
        [
            ["Mette", "Lund", "+45 20 11 22 33", "mette@example.com", "1001", "01-03-2026", "Medarbejder", "Foder",
                "da", "Navn på ejendom", "Nej", "4"],
            ["Ion", "Rusu", "+40 723 556 677", "", "1002", "15-01-2026", "Medarbejder", "", "en",
                "Navn på ejendom; Navn på en anden ejendom", "Nej", "12"]
        ];
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            var csv = new StringBuilder();
            foreach (var line in rows.Prepend(headers.Cast<object>().ToList()))
            {
                csv.Append(string.Join(';', line.Select(x => CsvField(x.ToString() ?? "")))).Append("\r\n");
            }

            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
            return (bytes, "text/csv; charset=utf-8", TemplateName + ".csv");
        }

        return (ChemicalXlsxWriter.Write("Medarbejdere", headers, rows),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", TemplateName + ".xlsx");
    }

    private static string CsvField(string value) =>
        value.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    private List<WorkerImportFileRow>? Parse(string? fileName, byte[] content, out string refusal)
    {
        refusal = "";
        try
        {
            return WorkerImportParser.Parse(fileName, content);
        }
        catch (WorkerImportMissingColumnsException e)
        {
            refusal = localization.GetString(WorkerImportErrors.MissingColumns, string.Join(", ", e.Headers));
            return null;
        }
        catch (ComplianceRequestException e)
        {
            refusal = Refusal(e);
            return null;
        }
    }

    /// <summary>A refusal's keys, localised and joined.</summary>
    private string Refusal(ComplianceRequestException e) =>
        string.Join(" ", e.ErrorKeys.Select(localization.GetString));

    /// <summary>One Klar row through Opret. A refusal is recorded and the caller goes on with the next row.</summary>
    private async Task<WorkerImportRowResultModel> CreateAsync(WorkerImportCheckedRow row)
    {
        string? message;
        try
        {
            var created = await workers.CreateAsync(row.Model, CancellationToken.None).ConfigureAwait(false);
            if (created.Success)
            {
                return row.TimeRegistration
                    ? await TimeRegistrationAsync(row, created.Model.SiteId).ConfigureAwait(false)
                    : Result(row, WorkerImportOutcomes.Imported, created.Model.SiteId, null);
            }

            message = localization.GetString(created.Message ?? "");
        }
        catch (ComplianceRequestException e)
        {
            message = Refusal(e);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Worker import: row {Row} could not be created", row.Row.RowNumber);
            message = localization.GetString(ComplianceTemplateErrors.UnexpectedError);
        }

        db.ChangeTracker.Clear();
        // Opret keeps the SDK worker when a later step fails (R9): say where to finish it.
        var sdk = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        var phone = row.Model.PhoneNumber;
        var site = await sdk.Workers.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.PhoneNumber == phone)
            .SelectMany(x => x.SiteWorkers.Where(s => s.WorkflowState != Removed).Select(s => (int?)s.SiteId))
            .FirstOrDefaultAsync().ConfigureAwait(false);
        return site is { } siteId
            ? Result(row, WorkerImportOutcomes.Partial, siteId,
                $"{message} {localization.GetString(WorkerImportErrors.Partial)}".Trim())
            : Result(row, WorkerImportOutcomes.Failed, null, message);
    }

    /// <summary>
    /// "Timeregistrering = Ja" after Opret. A failure leaves the worker created and says so (partial, with the reason);
    /// nothing is rolled back.
    /// </summary>
    private async Task<WorkerImportRowResultModel> TimeRegistrationAsync(WorkerImportCheckedRow row, int siteId)
    {
        string reason;
        try
        {
            var saved = await workers.EnableTimeRegistrationAsync(siteId).ConfigureAwait(false);
            if (saved.Success)
            {
                return Result(row, WorkerImportOutcomes.Imported, siteId, null);
            }

            reason = saved.Message ?? "";
        }
        catch (ComplianceRequestException e)
        {
            reason = Refusal(e);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Worker import: time registration of row {Row} could not be saved", row.Row.RowNumber);
            reason = localization.GetString(ComplianceTemplateErrors.UnexpectedError);
        }

        db.ChangeTracker.Clear();
        return Result(row, WorkerImportOutcomes.Partial, siteId,
            $"{localization.GetString(WorkerImportErrors.TimeRegistrationNotSaved)} {reason}".Trim());
    }

    private static WorkerImportRowResultModel Result(WorkerImportCheckedRow row, string outcome, int? siteId,
        string? message) => new()
    {
        RowNumber = row.Row.RowNumber,
        Name = $"{row.Model.FirstName} {row.Model.LastName}".Trim(),
        Outcome = outcome,
        SiteId = siteId,
        Message = message
    };

    private WorkerImportRowModel Preview(WorkerImportCheckedRow row) => new()
    {
        RowNumber = row.Row.RowNumber,
        Status = row.Status,
        FirstName = row.Model.FirstName ?? "",
        LastName = row.Model.LastName ?? "",
        Phone = row.Model.PhoneNumber ?? "",
        Email = row.Model.Email ?? "",
        EmployeeNo = row.Model.EmployeeNo ?? "",
        HireDate = row.Model.HireDate,
        RoleName = row.RoleName,
        Groups = row.Groups,
        Properties = row.Properties,
        LanguageCode = row.Model.LanguageCode ?? "da",
        ReferencePeriodMonths = row.Model.ReferencePeriodMonths,
        Issues = Issues(row)
    };

    /// <summary>Opret's keys are localised as they are; the import's codes are "ComplianceWorkerImport‹code›".</summary>
    private List<WorkerImportIssueModel> Issues(WorkerImportCheckedRow row) =>
        row.Issues.Select(x =>
        {
            var key = x.Code.StartsWith("ComplianceWorker", StringComparison.Ordinal) ? x.Code : ImportKeyPrefix + x.Code;
            return new WorkerImportIssueModel
            {
                Code = x.Code,
                Kind = x.IsError ? "error" : "warning",
                Message = x.Value == null ? localization.GetString(key) : localization.GetString(key, x.Value),
                Value = x.Value
            };
        }).ToList();

    private async Task<WorkerImportLookup> LookupAsync(CancellationToken ct)
    {
        var sdk = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        var roles = await db.WorkerRoles.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.Key, x.Name }).ToListAsync(ct).ConfigureAwait(false);
        // Opret's group picker offers every live tag, so the file matches the same names.
        var tags = await sdk.Tags.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.Name }).ToListAsync(ct).ConfigureAwait(false);
        var properties = await db.Properties.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Name }).ToListAsync(ct).ConfigureAwait(false);
        var languages = await sdk.Languages.AsNoTracking().Where(x => x.IsActive)
            .Select(x => x.LanguageCode).ToListAsync(ct).ConfigureAwait(false);
        var liveWorkers = await sdk.Workers.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.PhoneNumber, x.EmployeeNo, x.Resigned }).ToListAsync(ct).ConfigureAwait(false);
        var siteNames = await sdk.Sites.AsNoTracking().Where(x => x.WorkflowState != Removed && x.Name != null)
            .Select(x => x.Name!).ToListAsync(ct).ConfigureAwait(false);
        return new WorkerImportLookup
        {
            Roles = roles.Select(x => (x.Id, x.Key ?? "", x.Name ?? "")).ToList(),
            DefaultRoleId = roles.FirstOrDefault(x => x.Key == DefaultRoleKey)?.Id,
            Groups = tags.Select(x => (x.Id, x.Name ?? "")).ToList(),
            Properties = properties.Select(x => (x.Id, x.Name ?? "")).ToList(),
            LanguageCodes = languages.Where(x => !string.IsNullOrEmpty(x)).ToList()!,
            Phones = liveWorkers.Select(x => WorkerImportRules.ToE164(x.PhoneNumber)).OfType<string>()
                .ToHashSet(StringComparer.Ordinal),
            EmployeeNos = liveWorkers.Where(x => !x.Resigned && !string.IsNullOrWhiteSpace(x.EmployeeNo))
                .Select(x => x.EmployeeNo!.Trim()).ToHashSet(StringComparer.Ordinal),
            SiteNames = siteNames.ToHashSet(StringComparer.OrdinalIgnoreCase)
        };
    }
}

internal static class WorkerImportOutcomes
{
    public const string Imported = "imported";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
    public const string Partial = "partial";
}
