#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <inheritdoc />
internal sealed class ControlReportService(
    BackendConfigurationPnDbContext dbContext,
    IControlReportRenderer renderer,
    IControlScopeReader scope,
    IEFormCoreService coreHelper,
    IUserService userService,
    ILogbookReportService? logbookReports = null) : IControlReportService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string MimePdf = "application/pdf";
    private const string MimeZip = "application/zip";

    /// <summary>The PDFs render one after another inside the request, so an interactive render is capped (ruling R-9).</summary>
    internal const int MaxPropertiesPerRender = 50;

    /// <summary>A folder chain deeper than this is not walked further (a cycle in the data cannot hang a read).</summary>
    private const int FolderDepthLimit = 32;

    /// <summary>Clock seam, as the Status service's: a test pins "today".</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    public async Task<OperationDataResult<ControlReportFormModel>> GetFormAsync(int? setId,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var sets = (await dbContext.ControlSets.AsNoTracking().Where(x => x.WorkflowState != Removed)
                .Select(x => new ControlReportSetOptionModel { Id = x.Id, Name = x.Name, IsLocked = x.IsLocked })
                .ToListAsync(ct).ConfigureAwait(false))
            .OrderByDescending(x => x.IsLocked)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Id)
            .ToList();
        // Each set's live property count, in one read: one report per property (the list's Ejendomme and Rapporter).
        // The same scope as IControlScopeReader.LivePropertiesAsync: live rollouts, their live properties.
        var setIds = sets.Select(x => x.Id).ToList();
        var propertyCounts = await (from rollout in dbContext.ControlRollouts.AsNoTracking()
                                    join row in dbContext.ControlRolloutProperties.AsNoTracking()
                                        on rollout.Id equals row.ControlRolloutId
                                    join property in dbContext.Properties.AsNoTracking()
                                        on row.PropertyId equals property.Id
                                    where setIds.Contains(rollout.ControlSetId) && rollout.WorkflowState != Removed
                                          && row.WorkflowState != Removed && property.WorkflowState != Removed
                                    select new { rollout.ControlSetId, row.PropertyId })
            .Distinct()
            .GroupBy(x => x.ControlSetId)
            .Select(g => new { SetId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.SetId, x => x.Count, ct).ConfigureAwait(false);
        foreach (var set in sets)
        {
            set.PropertyCount = propertyCounts.GetValueOrDefault(set.Id);
        }

        var form = new ControlReportFormModel
        {
            Sets = sets, Logbooks = await LogbooksOnAsync(ct).ConfigureAwait(false)
                ? await logbookReports!.OptionsAsync(ct).ConfigureAwait(false)
                : null
        };
        if (setId is not { } id)
        {
            return new OperationDataResult<ControlReportFormModel>(true, form);
        }

        if (sets.All(x => x.Id != id))
        {
            throw ComplianceRequestException.NotFound(ControlReportErrors.SetNotFound);
        }

        form.SetId = id;
        var propertyIds = await scope.LivePropertiesAsync(id, ct).ConfigureAwait(false);
        var properties = await dbContext.Properties.AsNoTracking().Where(x => propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => new ControlReportPropertyOptionModel
            {
                Id = x.Id, Name = x.Name, Chr = string.IsNullOrWhiteSpace(x.CHR) ? null : x.CHR
            }, ct).ConfigureAwait(false);
        form.Properties = propertyIds.Where(properties.ContainsKey).Select(x => properties[x]).ToList();
        (form.Folders, form.Templates) = await FolderTreeAsync(id, ct).ConfigureAwait(false);
        return new OperationDataResult<ControlReportFormModel>(true, form);
    }

    public async Task<OperationDataResult<ComplianceExportFileModel>> RenderAsync(ControlReportSpecModel spec,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        // L5: with the logbook switch off the field is not read, so the render is a set's as before.
        if (spec.LogbookTemplateId != null && await LogbooksOnAsync(ct).ConfigureAwait(false))
        {
            return await logbookReports!.RenderAsync(spec,
                await userService.GetCurrentUserLanguage().ConfigureAwait(false),
                ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow()), ct).ConfigureAwait(false);
        }

        var (propertyIds, from, to, language) = await ResolveAsync(spec, ct).ConfigureAwait(false);

        // Every PDF is made before anything is answered: one that fails fails the request, never a partial zip.
        var reports = new List<RenderedControlReport>();
        foreach (var propertyId in propertyIds)
        {
            try
            {
                reports.Add(await renderer.RenderPropertyAsync(spec, propertyId, from, to, language, ct)
                    .ConfigureAwait(false));
            }
            catch (ControlReportRenderException)
            {
                throw ComplianceRequestException.BadRequest(ControlReportErrors.RenderFailed);
            }
        }

        if (reports.Count == 1)
        {
            return Ok(new MemoryStream(reports[0].Pdf), reports[0].FileName, MimePdf);
        }

        var setName = await dbContext.ControlSets.AsNoTracking().Where(x => x.Id == spec.SetId)
            .Select(x => x.Name).FirstAsync(ct).ConfigureAwait(false);
        return Ok(await ZipAsync(reports.Select(x => (x.FileName, x.Pdf)).ToList(), ct).ConfigureAwait(false), ControlReportFileNames.ZipName(setName, ControlReportFileNames.PeriodText(spec.PeriodKind,
            from, to)), MimeZip);
    }

    /// <summary>
    /// What a render and a preview share, so their refusals are identical: the properties of the spec (validated; at
    /// most <see cref="MaxPropertiesPerRender"/>), the resolved period and the user's language.
    /// </summary>
    private async Task<(IReadOnlyList<int> PropertyIds, DateTime From, DateTime To, Language Language)> ResolveAsync(
        ControlReportSpecModel spec, CancellationToken ct)
    {
        var propertyIds = await renderer.ResolvePropertiesAsync(spec, ct).ConfigureAwait(false);
        if (propertyIds.Count > MaxPropertiesPerRender)
        {
            throw ComplianceRequestException.BadRequest(ControlReportErrors.TooManyProperties);
        }

        var (from, to) = ControlReportPeriods.Resolve(spec.PeriodKind, spec.PeriodYear, spec.PeriodFrom,
            spec.PeriodTo, ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow()));
        var language = await userService.GetCurrentUserLanguage().ConfigureAwait(false);
        return (propertyIds, from, to, language);
    }

    public async Task<OperationDataResult<ControlReportPreviewModel>> PreviewAsync(ControlReportSpecModel spec,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var (propertyIds, from, to, language) = await ResolveAsync(spec, ct).ConfigureAwait(false);
        var preview = new ControlReportPreviewModel();
        foreach (var propertyId in propertyIds)
        {
            var data = await renderer.ReadDataAsync(spec, propertyId, from, to, language, ct).ConfigureAwait(false);
            preview.Documents.Add(ControlReportPreviewDocumentModel.FromData(propertyId, data));
        }

        return new OperationDataResult<ControlReportPreviewModel>(true, preview);
    }

    /// <summary>One entry per report, named by <see cref="UniqueNames"/>; rewound and ready to answer.</summary>
    internal static async Task<MemoryStream> ZipAsync(IReadOnlyList<(string FileName, byte[] Pdf)> reports,
        CancellationToken ct)
    {
        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (report, name) in reports.Zip(UniqueNames(reports.Select(x => x.FileName))))
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(report.Pdf, ct).ConfigureAwait(false);
            }
        }

        zip.Position = 0;
        return zip;
    }

    /// <summary>The names in order; a name met before gets " (2)", " (3)" … before its extension.</summary>
    internal static IEnumerable<string> UniqueNames(IEnumerable<string> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var unique = name;
            for (var n = 2; !used.Add(unique); n++)
            {
                unique = $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
            }

            yield return unique;
        }
    }

    private static OperationDataResult<ComplianceExportFileModel> Ok(Stream content, string fileName,
        string mimeType) =>
        new(true, new ComplianceExportFileModel { Content = content, FileName = fileName, MimeType = mimeType });

    /// <summary>
    /// The set's templates under their live control folders: the folders that hold a template of the set, with the
    /// folders above them, as a tree; and the templates that lie in no live folder.
    /// </summary>
    private async Task<(List<ControlReportFolderOptionModel> Folders, List<ControlReportTemplateOptionModel> Unfiled)>
        FolderTreeAsync(int setId, CancellationToken ct)
    {
        var templates = await (from row in dbContext.ControlSetTemplates.AsNoTracking()
                               join template in dbContext.ControlTemplates on row.ControlTemplateId equals template.Id
                               where row.ControlSetId == setId && row.WorkflowState != Removed
                               orderby row.SortOrder, row.Id
                               select new { template.Id, template.CheckListId, template.ControlFolderId })
            .ToListAsync(ct).ConfigureAwait(false);
        templates = templates.DistinctBy(x => x.Id).ToList();
        var folders = await dbContext.ControlFolders.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.ParentId, x.Name, x.SortOrder })
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
        var formIds = templates.Select(x => x.CheckListId).Distinct().ToList();
        var names = (await sdk.CheckListTranslations.AsNoTracking()
                .Where(x => formIds.Contains(x.CheckListId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .Select(x => new { x.CheckListId, x.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.CheckListId)
            .ToDictionary(g => g.Key, g => g.First().Text ?? "");

        var templatesIn = new Dictionary<int, List<ControlReportTemplateOptionModel>>();
        var unfiled = new List<ControlReportTemplateOptionModel>();
        var shown = new HashSet<int>();

        // The folder and every live folder above it are shown.
        void ShowChain(int folderId)
        {
            int? current = folderId;
            var depth = 0;
            while (depth <= FolderDepthLimit && current is { } c && folders.ContainsKey(c) && shown.Add(c))
            {
                current = folders[c].ParentId;
                depth++;
            }
        }

        foreach (var template in templates)
        {
            var option = new ControlReportTemplateOptionModel
            {
                Id = template.Id, Name = names.GetValueOrDefault(template.CheckListId, "")
            };
            if (template.ControlFolderId is not { } folderId || !folders.ContainsKey(folderId))
            {
                unfiled.Add(option);
                continue;
            }

            if (!templatesIn.TryGetValue(folderId, out var list))
            {
                templatesIn[folderId] = list = [];
            }

            list.Add(option);
            ShowChain(folderId);
        }

        // A shown folder whose parent is not shown (none, or removed) is a top-level folder (key 0).
        var children = shown
            .GroupBy(x => folders[x].ParentId is { } parent && shown.Contains(parent) ? parent : 0)
            .ToDictionary(g => g.Key, g => g.ToList());

        List<ControlReportFolderOptionModel> Nodes(int parentKey, int depth)
        {
            if (depth > FolderDepthLimit || !children.TryGetValue(parentKey, out var ids))
            {
                return [];
            }

            return ids.Select(x => folders[x])
                .OrderBy(x => x.SortOrder).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.Id)
                .Select(x => new ControlReportFolderOptionModel
                {
                    Id = x.Id, Name = x.Name ?? "", Children = Nodes(x.Id, depth + 1),
                    Templates = templatesIn.GetValueOrDefault(x.Id) ?? []
                })
                .ToList();
        }

        return (Nodes(0, 0), unfiled);
    }

    /// <summary>Logbook reports are offered while the logbook switch is on and the service is registered (L5).</summary>
    private async Task<bool> LogbooksOnAsync(CancellationToken ct) =>
        logbookReports != null && await LogbooksSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false);

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.ModuleOff);
        }
    }
}
