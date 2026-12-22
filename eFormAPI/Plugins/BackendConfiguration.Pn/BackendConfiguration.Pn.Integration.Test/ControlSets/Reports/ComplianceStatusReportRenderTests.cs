#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.IO.Compression;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;

/// <summary>
/// The interactive render of the "Rapporter" tab (p4s5): one PDF per property through the report reader, the builder,
/// today's Word writer and the PDF seam (<see cref="ComplianceStatusReportTestBase.FakePdf"/>, no soffice). The module
/// switch is on. The period is all of 2025, in the past, so no test depends on the day it runs.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportRenderTests : ComplianceStatusReportTestBase
{
    private const string Period = "01.01.2025-31.12.2025";

    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static ControlReportSpecModel SpecOf(int setId, params int[] propertyIds) => new()
    {
        SetId = setId, PropertyIds = propertyIds.Length == 0 ? null : propertyIds.ToList(),
        PeriodKind = ControlReportPeriodKind.Free, PeriodFrom = D(2025, 1, 1), PeriodTo = D(2025, 12, 31)
    };

    private Task<Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationDataResult<
        Infrastructure.Models.ComplianceReport.ComplianceExportFileModel>> RenderAsync(ControlReportSpecModel spec) =>
        RequestAsync((IControlReportService x) => x.RenderAsync(spec, CancellationToken.None));

    /// <summary>The refusal's status and key, or (0, "") when the render was not refused.</summary>
    private async Task<(int Status, string Key)> RefusedAsync(ControlReportSpecModel spec)
    {
        try
        {
            await RenderAsync(spec);
            return (0, "");
        }
        catch (ComplianceRequestException e)
        {
            return (e.StatusCode, e.ErrorKeys.Single());
        }
    }

    /// <summary>The controller's answer to the spec, as a request gets it (a real HttpContext for the headers).</summary>
    private Task<(IActionResult Result, HttpContext Http)> PostAsync(ControlReportSpecModel spec,
        CancellationToken requestAborted = default) =>
        RequestAsync(async (IServiceProvider sp) =>
        {
            var controller = new ComplianceReportsController(sp.GetRequiredService<IControlReportService>(),
                sp.GetRequiredService<IBackendConfigurationLocalizationService>())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { RequestAborted = requestAborted }
                }
            };
            return (await controller.Render(spec), controller.HttpContext);
        });

    private async Task SetChrAsync(int propertyId, string? chr)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.Properties.Where(x => x.Id == propertyId).ExecuteUpdateAsync(x => x.SetProperty(p => p.CHR, chr));
    }

    private async Task<string> SetNameAsync(int setId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlSets.Where(x => x.Id == setId).Select(x => x.Name).SingleAsync();
    }

    /// <summary>
    /// A set of one template rolled out to the tenant's property (CHR 12345) and to a second property "Nabogården"
    /// without a CHR. Not run: no control exists yet, so each property's report says it has no rounds.
    /// </summary>
    private async Task<(int SetId, int TemplateId, int SecondPropertyId)> TwoPropertySetAsync()
    {
        var second = await SeedPropertyAsync("Nabogården");
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var template = await TemplateAsync("Vandsystem", new SeedField("Aflæst"));
        var setId = await SetWithAsync($"Miljø {Guid.NewGuid():N}", (template, ControlAppliesTo.Property));
        await CreateRolloutAsync(NewRollout(setId, group, PropertyId, second));
        await SetChrAsync(PropertyId, "12345");
        await SetChrAsync(second, null);
        return (setId, template, second);
    }

    // ------------------------------------------------------------------ the output

    [Test]
    public async Task Render_OneProperty_Pdf_NameWithChr()
    {
        var group = await SeedWorkerTagAsync("Hold Vand", PropertyId, SiteId);
        var template = await TemplateAsync("Vandsystem", new SeedField("Aflæst"));
        var (linkId, planningId, _) = await SeedRunningControlAsync(PropertyId, template, group);
        await SetChrAsync(PropertyId, "12345");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var setId = await (from link in db.ControlTaskLinks
                           join rollout in db.ControlRollouts on link.ControlRolloutId equals rollout.Id
                           where link.Id == linkId
                           select rollout.ControlSetId).SingleAsync();
        await SeedAnsweredRoundAsync(planningId, PropertyId, D(2025, 3, 4), D(2025, 3, 4).AddHours(9), SiteId,
            new Dictionary<int, string>());
        var setName = await SetNameAsync(setId);

        var rendered = await RenderAsync(SpecOf(setId));

        Assert.That(rendered.Success, Is.True, rendered.Message);
        Assert.That(rendered.Model.MimeType, Is.EqualTo("application/pdf"));
        Assert.That(rendered.Model.FileName, Is.EqualTo($"Kontrolrapport {setName} – CHR 12345 – {Period}.pdf"));
        var text = FakeControlReportPdfConverter.Read(((MemoryStream)rendered.Model.Content).ToArray());
        Assert.That(text, Is.Not.Null, "the PDF is the converter's");
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain($"Kontrolrapport · {setName}"));
            Assert.That(text, Does.Contain("CHR 12345"));
            Assert.That(text, Does.Contain("Periode: 01.01.2025 – 31.12.2025"),
                "a period that ended before today is read whole");
            Assert.That(text, Does.Contain("Vandsystem"), "the control is in the report");
            Assert.That(text, Does.Not.Contain("Ingen runder i perioden"), "its round is in the report");
        });

        // The route answers the file as the Compliance export does.
        var (result, http) = await PostAsync(SpecOf(setId));
        var file = result as FileStreamResult;
        Assert.That(file, Is.Not.Null, result.GetType().Name);
        Assert.That(file!.ContentType, Is.EqualTo("application/pdf"));
        Assert.That(http.Response.Headers.ContentDisposition.ToString(),
            Does.StartWith("attachment; filename=\"Kontrolrapport ").And.Contain("filename*=UTF-8''Kontrolrapport%20"));
    }

    [Test]
    public async Task Render_TwoProperties_Zip_OneEntryEach_NameFallbackWithoutChr()
    {
        var (setId, _, second) = await TwoPropertySetAsync();
        var setName = await SetNameAsync(setId);

        var rendered = await RenderAsync(SpecOf(setId));

        Assert.That(rendered.Success, Is.True, rendered.Message);
        Assert.That(rendered.Model.MimeType, Is.EqualTo("application/zip"));
        Assert.That(rendered.Model.FileName, Is.EqualTo($"Kontrolrapporter {setName} – {Period}.zip"));
        using var zip = new ZipArchive(rendered.Model.Content, ZipArchiveMode.Read);
        var entries = zip.Entries.ToDictionary(x => x.FullName, x =>
        {
            using var stream = x.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return FakeControlReportPdfConverter.Read(copy.ToArray());
        });
        var withChr = $"Kontrolrapport {setName} – CHR 12345 – {Period}.pdf";
        var withName = $"Kontrolrapport {setName} – Nabogården – {Period}.pdf";
        Assert.That(entries.Keys, Is.EquivalentTo(new[] { withChr, withName }));
        Assert.Multiple(() =>
        {
            Assert.That(entries[withChr], Does.Contain("CHR 12345"));
            Assert.That(entries[withName], Does.Contain("Nabogården").And.Not.Contain("CHR "),
                "a property without a CHR is named by its name, and it gets its PDF with no rounds");
        });
        Assert.That(FakePdf.Converted, Has.Count.EqualTo(2));

        // Only the chosen property: a single PDF again.
        var one = await RenderAsync(SpecOf(setId, second));
        Assert.That(one.Model.FileName, Is.EqualTo(withName));
    }

    // ------------------------------------------------------------------ refusals

    [Test]
    public async Task Render_PropertyNotInSet_Refused()
    {
        var (setId, _, _) = await TwoPropertySetAsync();
        var outside = await SeedPropertyAsync("Udenfor");

        Assert.That(await RefusedAsync(SpecOf(setId, PropertyId, outside)),
            Is.EqualTo((400, ControlReportErrors.PropertyNotInSet)));
        Assert.That(await RefusedAsync(new ControlReportSpecModel
            {
                SetId = setId, PropertyIds = [], PeriodKind = ControlReportPeriodKind.YearToDate
            }),
            Is.EqualTo((400, ControlReportErrors.PropertyNotInSet)), "no property chosen");
        Assert.That(await RefusedAsync(SpecOf(setId + 1000)), Is.EqualTo((404, ControlReportErrors.SetNotFound)));
        Assert.That(await RefusedAsync(new ControlReportSpecModel
            {
                SetId = setId, PeriodKind = ControlReportPeriodKind.Free, PeriodFrom = D(2025, 2, 1),
                PeriodTo = D(2025, 1, 1)
            }),
            Is.EqualTo((400, ControlReportErrors.InvalidPeriod)));
        Assert.That(FakePdf.Converted, Is.Empty, "nothing is rendered before the spec is valid");

        // The route answers a refusal with its status and the message.
        var (result, _) = await PostAsync(SpecOf(setId, outside));
        var refused = result as ObjectResult;
        Assert.That(refused?.StatusCode, Is.EqualTo(400));
        Assert.That(refused!.Value, Is.InstanceOf<string>().And.Not.Empty);
        var (missing, _) = await PostAsync(SpecOf(setId + 1000));
        Assert.That((missing as ObjectResult)?.StatusCode, Is.EqualTo(404));
    }

    [Test]
    public async Task Render_MoreThan50_Refused()
    {
        var template = await TemplateAsync("Vandsystem", new SeedField("Aflæst"));
        var setId = await SetWithAsync($"Stort {Guid.NewGuid():N}", (template, ControlAppliesTo.Property));
        var rolloutId = await RolloutAsync(setId);
        var propertyIds = new List<int>();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            for (var i = 1; i <= 51; i++)
            {
                // Ids of their own: the tenant's seeded properties take explicit ids from 720000.
                var property = new BcProperty
                {
                    Id = 990000 + i, Name = $"Ejendom {i:D2}", CreatedByUserId = 1, UpdatedByUserId = 1
                };
                await property.Create(db);
                await new ControlRolloutProperty
                {
                    ControlRolloutId = rolloutId, PropertyId = property.Id, CreatedByUserId = 1, UpdatedByUserId = 1
                }.Create(db);
                propertyIds.Add(property.Id);
            }
        }

        Assert.That(await RefusedAsync(SpecOf(setId)), Is.EqualTo((400, ControlReportErrors.TooManyProperties)),
            "all properties: 51");
        Assert.That(await RefusedAsync(SpecOf(setId, propertyIds.ToArray())),
            Is.EqualTo((400, ControlReportErrors.TooManyProperties)));
        Assert.That(FakePdf.Converted, Is.Empty);
        Assert.That(await RequestAsync((IControlReportRenderer x) =>
                x.ResolvePropertiesAsync(SpecOf(setId), CancellationToken.None)), Has.Count.EqualTo(51),
            "the renderer itself has no cap (saving and the monthly run)");

        var fifty = await RenderAsync(SpecOf(setId, propertyIds.Take(50).ToArray()));
        Assert.That(fifty.Success, Is.True, fifty.Message);
        using var zip = new ZipArchive(fifty.Model.Content, ZipArchiveMode.Read);
        Assert.That(zip.Entries, Has.Count.EqualTo(50));
    }

    [Test]
    public async Task Render_AllControlsUnticked_Refused()
    {
        var (setId, template, _) = await TwoPropertySetAsync();
        int emptyFolder;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var folder = new ControlFolder { Name = "Tom", SortOrder = 1, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await folder.Create(db);
            emptyFolder = folder.Id;
        }

        var unticked = SpecOf(setId);
        unticked.ExcludedTemplateIds = [template];
        var otherFolder = SpecOf(setId);
        otherFolder.ControlFolderId = emptyFolder;

        Assert.That(await RefusedAsync(unticked), Is.EqualTo((400, ControlReportErrors.NoControls)));
        Assert.That(await RefusedAsync(otherFolder), Is.EqualTo((400, ControlReportErrors.NoControls)),
            "the folder holds none of the set's templates");
        Assert.That(FakePdf.Converted, Is.Empty);
    }

    [Test]
    public async Task Render_OnePropertyFails_WholeRequestFails_NoPartialZip()
    {
        var (setId, _, _) = await TwoPropertySetAsync();
        FakePdf.FailFor("Nabogården");

        Assert.That(await RefusedAsync(SpecOf(setId)), Is.EqualTo((400, ControlReportErrors.RenderFailed)));
        Assert.That(FakePdf.Converted.Any(x => x.Contains("Nabogården")), Is.True, "its conversion was tried");

        var (result, http) = await PostAsync(SpecOf(setId));
        var refused = result as ObjectResult;
        Assert.That(refused?.StatusCode, Is.EqualTo(400), result.GetType().Name);
        Assert.That(refused!.Value, Is.InstanceOf<string>().And.Not.Empty);
        Assert.That(http.Response.Headers.ContentDisposition.ToString(), Is.Empty, "no file, not even part of one");

        // The other property alone still renders.
        var alone = await RenderAsync(SpecOf(setId, PropertyId));
        Assert.That(alone.Success, Is.True, alone.Message);
    }

    /// <summary>
    /// A client that goes away mid-render is no failure: the route answers nothing (an empty result), not a 400 and
    /// not RunAsync's generic failure, which would send the cancellation to Sentry.
    /// </summary>
    [Test]
    public async Task Render_ClientAbort_AnswersNothing_NotAFailure()
    {
        var (setId, _, _) = await TwoPropertySetAsync();
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();

        var (result, http) = await PostAsync(SpecOf(setId), aborted.Token);

        Assert.That(result, Is.InstanceOf<EmptyResult>(), (result as ObjectResult)?.Value?.ToString());
        Assert.That(http.Response.StatusCode, Is.EqualTo(200), "no refusal status was set");
        Assert.That(http.Response.Headers.ContentDisposition.ToString(), Is.Empty);
        Assert.That(FakePdf.Converted, Is.Empty);
    }

    // ------------------------------------------------------------------ the form

    [Test]
    public async Task Form_SetsPropertiesAndFolderTree()
    {
        var (setId, template, second) = await TwoPropertySetAsync();
        var unfiled = await TemplateAsync("Gyllebeholder", new SeedField("Niveau"));
        await SetsAsync(x => x.ReplaceTemplatesAsync(setId,
        [
            new Infrastructure.Models.ComplianceControlSets.ControlSetTemplateModel
                { ControlTemplateId = template, AppliesTo = ControlAppliesTo.Property },
            new Infrastructure.Models.ComplianceControlSets.ControlSetTemplateModel
                { ControlTemplateId = unfiled, AppliesTo = ControlAppliesTo.Property }
        ]));
        int top, child;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var parent = new ControlFolder { Name = "Tilsyn", SortOrder = 1, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await parent.Create(db);
            var below = new ControlFolder
            {
                Name = "Vand", ParentId = parent.Id, SortOrder = 1, CreatedByUserId = 1, UpdatedByUserId = 1
            };
            await below.Create(db);
            await new ControlFolder { Name = "Ubrugt", SortOrder = 2, CreatedByUserId = 1, UpdatedByUserId = 1 }
                .Create(db);
            (top, child) = (parent.Id, below.Id);
            await db.ControlTemplates.Where(x => x.Id == template)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.ControlFolderId, child));
        }

        var bare = await RequestAsync((IControlReportService x) => x.GetFormAsync(null, CancellationToken.None));
        Assert.That(bare.Model.Sets.Select(x => x.Id), Does.Contain(setId));
        Assert.That(bare.Model.Properties, Is.Empty);

        var form = (await RequestAsync((IControlReportService x) => x.GetFormAsync(setId, CancellationToken.None)))
            .Model;
        Assert.Multiple(() =>
        {
            Assert.That(form.SetId, Is.EqualTo(setId));
            Assert.That(form.Properties.Select(x => (x.Id, x.Chr)),
                Is.EquivalentTo(new[] { (PropertyId, (string?)"12345"), (second, null) }));
            Assert.That(form.Folders.Select(x => x.Id), Is.EqualTo(new[] { top }), "only folders that hold the set's templates");
            Assert.That(form.Folders.Single().Templates, Is.Empty);
            Assert.That(form.Folders.Single().Children.Select(x => (x.Id, x.Name)), Is.EqualTo(new[] { (child, "Vand") }));
            Assert.That(form.Folders.Single().Children.Single().Templates.Select(x => (x.Id, x.Name)),
                Is.EqualTo(new[] { (template, "Vandsystem") }));
            Assert.That(form.Templates.Select(x => (x.Id, x.Name)), Is.EqualTo(new[] { (unfiled, "Gyllebeholder") }));
        });

        var missing = 0;
        try
        {
            await RequestAsync((IControlReportService x) => x.GetFormAsync(setId + 1000, CancellationToken.None));
        }
        catch (ComplianceRequestException e) when (e.ErrorKeys.Single() == ControlReportErrors.SetNotFound)
        {
            missing = e.StatusCode;
        }

        Assert.That(missing, Is.EqualTo(404));
    }
}
