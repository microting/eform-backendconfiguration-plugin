#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.AssignmentWorker;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormCaseTemplateBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using CaseTemplateFolder = Microting.eFormCaseTemplateBase.Infrastructure.Data.Entities.Folder;
using SdkFolder = Microting.eForm.Infrastructure.Data.Entities.Folder;

/// <summary>
/// R13's shared assign service (spec 2026-12-26-compliance-bulk-assign-r13-design.md), used by the new view only: it
/// checks the site and the properties are live before any write, skips a live row, revives a removed one, and removes
/// this call's rows again when the deploy fails. The old Create is not touched (AssignCreateDocumentIdTests).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleSwitchOnPropertyWorkerAssignTests : LederWorkerTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private Task<OperationResult> AssignAsync(int siteId, IEnumerable<int> propertyIds, bool taskManagement = false,
        Func<Task>? afterDeploy = null) =>
        PropertyWorkerAssignHelper.AssignAsync(new PropertyAssignWorkersModel
            {
                SiteId = siteId,
                TaskManagementEnabled = taskManagement,
                Assignments = propertyIds
                    .Select(id => new PropertyAssignmentWorkerModel { PropertyId = id, IsChecked = true }).ToList()
            }, Core, ServiceCaller(ActorId, isAdmin: true), BackendConfigurationPnDbContext!, CaseTemplatePnDbContext!,
            null, TestContextLogger<ComplianceModuleSwitchOnPropertyWorkerAssignTests>.Instance, afterDeploy);

    private Task<List<Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PropertyWorker>> RowsAsync(
        int siteId, int propertyId) =>
        BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .Where(x => x.WorkerId == siteId && x.PropertyId == propertyId).OrderBy(x => x.Id).ToListAsync();

    [Test]
    public async Task Assign_Twice_MakesNoSecondRow_AndLeavesTheSkippedRowsFlag()
    {
        var worker = await CreateWorkerAsync();
        var property = await PropertyAsync();

        var first = await AssignAsync(worker.SiteId, [property.Id, property.Id]);
        var second = await AssignAsync(worker.SiteId, [property.Id], taskManagement: true);

        Assert.That(first.Success && second.Success, Is.True, first.Message + second.Message);
        // The service localises the answer, and the real localizer throws on a null key.
        Assert.That(new[] { first.Message, second.Message },
            Is.All.EqualTo(PropertyWorkerAssignHelper.AssignedKey), "the skip and the create both answer with a key");
        var rows = await RowsAsync(worker.SiteId, property.Id);
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].TaskManagementEnabled, Is.False, "a skipped row is left as it is");
    }

    [Test]
    public async Task Assign_ARemovedRow_IsRevived_NotDuplicated()
    {
        var worker = await CreateWorkerAsync();
        var property = await PropertyAsync();
        var old = await LinkAsync(property.Id, worker.SiteId);
        old.EntityItemId = 4242;
        await old.Update(BackendConfigurationPnDbContext!);
        await old.Delete(BackendConfigurationPnDbContext!);

        var result = await AssignAsync(worker.SiteId, [property.Id], taskManagement: true);

        Assert.That(result.Success, Is.True, result.Message);
        var rows = await RowsAsync(worker.SiteId, property.Id);
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(rows[0].Id, Is.EqualTo(old.Id));
            Assert.That(rows[0].WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(rows[0].EntityItemId, Is.Null, "the old entity item was deleted with the unassign");
            Assert.That(rows[0].TaskManagementEnabled, Is.True, "the call's task flag");
        });
    }

    [Test]
    public async Task Assign_ARemovedProperty_IsRefused_AndWritesNothing()
    {
        var worker = await CreateWorkerAsync();
        var live = await PropertyAsync();
        var removed = await PropertyAsync();
        await removed.Delete(BackendConfigurationPnDbContext!);

        var result = await AssignAsync(worker.SiteId, [live.Id, removed.Id]);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo(PropertyWorkerAssignHelper.PropertyNotFoundKey));
        Assert.That(await RowsAsync(worker.SiteId, live.Id), Is.Empty);
        Assert.That(await RowsAsync(worker.SiteId, removed.Id), Is.Empty);
    }

    [Test]
    public async Task Assign_ARemovedSite_IsRefused_AndWritesNothing()
    {
        var worker = await CreateWorkerAsync();
        var property = await PropertyAsync();
        var site = await MicrotingDbContext!.Sites.SingleAsync(x => x.Id == worker.SiteId);
        site.WorkflowState = Removed;
        await MicrotingDbContext.SaveChangesAsync();

        var result = await AssignAsync(worker.SiteId, [property.Id]);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo(PropertyWorkerAssignHelper.SiteNotFoundKey));
        Assert.That(await RowsAsync(worker.SiteId, property.Id), Is.Empty);
    }

    [Test]
    public async Task Assign_DeploysThePropertysDocumentToTheWorker()
    {
        var scene = await DocumentSceneAsync();

        var result = await AssignAsync(scene.NewWorker.SiteId, [scene.PropertyId]);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await HasDocumentSiteAsync(scene.DocumentId, scene.NewWorker.SiteId), Is.True);
        Assert.That(await HasDocumentSiteAsync(scene.DocumentId, scene.OtherWorker.SiteId), Is.True);
    }

    [Test]
    public async Task Assign_FailingAfterTheDeploy_RemovesThisCallsRows_AndLeavesTheRest()
    {
        var scene = await DocumentSceneAsync();
        var revivedProperty = await PropertyAsync();
        var revived = await LinkAsync(revivedProperty.Id, scene.NewWorker.SiteId);
        await revived.Delete(BackendConfigurationPnDbContext!);
        var skippedProperty = await PropertyAsync();
        var skipped = await LinkAsync(skippedProperty.Id, scene.NewWorker.SiteId);

        var result = await AssignAsync(scene.NewWorker.SiteId,
            [scene.PropertyId, revivedProperty.Id, skippedProperty.Id],
            afterDeploy: () => throw new InvalidOperationException("forced deploy failure"));

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo(PropertyWorkerAssignHelper.DeployFailedKey));
        var created = await RowsAsync(scene.NewWorker.SiteId, scene.PropertyId);
        var revivedRows = await RowsAsync(scene.NewWorker.SiteId, revivedProperty.Id);
        var skippedRows = await RowsAsync(scene.NewWorker.SiteId, skippedProperty.Id);
        var workerHasDocument = await HasDocumentSiteAsync(scene.DocumentId, scene.NewWorker.SiteId);
        var otherHasDocument = await HasDocumentSiteAsync(scene.DocumentId, scene.OtherWorker.SiteId);
        Assert.Multiple(() =>
        {
            Assert.That(created.Select(x => x.WorkflowState), Is.EqualTo(new[] { Removed }), "the created row");
            Assert.That(revivedRows.Select(x => x.WorkflowState), Is.EqualTo(new[] { Removed }), "the revived row");
            Assert.That(skippedRows.Select(x => (x.Id, x.WorkflowState)),
                Is.EqualTo(new[] { (skipped.Id, Constants.WorkflowStates.Created) }), "the skipped row is untouched");
            Assert.That(workerHasDocument, Is.False, "the document is taken back from the worker");
            Assert.That(otherHasDocument, Is.True, "the other worker gets the document again");
        });
    }

    private sealed record DocumentScene(int PropertyId, int DocumentId, Worker NewWorker, Worker OtherWorker);

    /// <summary>A property with a document already deployed to its one worker, and a second worker without access.</summary>
    private async Task<DocumentScene> DocumentSceneAsync()
    {
        var caseTemplateDb = CaseTemplatePnDbContext!;
        var newWorker = await CreateWorkerAsync();
        var otherWorker = await CreateWorkerAsync();
        var property = await PropertyAsync();
        await LinkAsync(property.Id, otherWorker.SiteId);
        var languageId = await MicrotingDbContext!.Sites.AsNoTracking()
            .Where(x => x.Id == newWorker.SiteId).Select(x => x.LanguageId).SingleAsync();
        var folder = new CaseTemplateFolder();
        await folder.Create(caseTemplateDb);
        var document = new Document
        {
            FolderId = folder.Id, Status = true, StartAt = DateTime.UtcNow.Date, EndAt = DateTime.UtcNow.Date.AddYears(1)
        };
        await document.Create(caseTemplateDb);
        await new DocumentTranslation
        {
            DocumentId = document.Id, LanguageId = languageId, Name = $"Document {Guid.NewGuid():N}", Description = ""
        }.Create(caseTemplateDb);
        await new DocumentUploadedData
        {
            DocumentId = document.Id, LanguageId = languageId, Extension = "pdf", Name = "", File = ""
        }.Create(caseTemplateDb);
        await new DocumentProperty { DocumentId = document.Id, PropertyId = property.Id }.Create(caseTemplateDb);
        var sdkFolder = new SdkFolder { Name = $"Folder {Guid.NewGuid():N}", Description = "" };
        await sdkFolder.Create(MicrotingDbContext!);
        await new FolderProperty { FolderId = folder.Id, PropertyId = property.Id, SdkFolderId = sdkFolder.Id }
            .Create(caseTemplateDb);
        await new DocumentSite { DocumentId = document.Id, SdkSiteId = otherWorker.SiteId, PropertyId = property.Id }
            .Create(caseTemplateDb);
        return new DocumentScene(property.Id, document.Id, newWorker, otherWorker);
    }

    private Task<bool> HasDocumentSiteAsync(int documentId, int siteId) =>
        CaseTemplatePnDbContext!.DocumentSites.AsNoTracking().AnyAsync(x =>
            x.DocumentId == documentId && x.SdkSiteId == siteId && x.WorkflowState != Removed);
}
