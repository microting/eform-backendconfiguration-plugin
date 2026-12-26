#nullable enable
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.AssignmentWorker;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormCaseTemplateBase.Infrastructure.Data.Entities;
using CaseTemplateFolder = Microting.eFormCaseTemplateBase.Infrastructure.Data.Entities.Folder;
using SdkFolder = Microting.eForm.Infrastructure.Data.Entities.Folder;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Assign Create redeploys the documents of every property it links the worker to (code review, roadmap R9). It must
/// collect DocumentProperty.DocumentId, as Update does, and not DocumentProperty.Id: with the row id it redeploys a
/// different document (or none) and the property's own documents never reach the new worker.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AssignCreateDocumentIdTests : LederWorkerTestBase
{
    [Test]
    public async Task Create_RedeploysThePropertysDocument_NotTheDocumentWhoseIdIsTheLinkRowId()
    {
        var caseTemplateDb = CaseTemplatePnDbContext!;
        var newWorker = await CreateWorkerAsync();
        var otherWorker = await CreateWorkerAsync();
        var property = await PropertyAsync();
        var otherProperty = await PropertyAsync();
        var languageId = await MicrotingDbContext!.Sites.AsNoTracking()
            .Where(x => x.Id == newWorker.SiteId).Select(x => x.LanguageId).SingleAsync();
        var folder = new CaseTemplateFolder();
        await folder.Create(caseTemplateDb);

        // Ids set explicitly, past every id in use (a margin, not +1, so no other insert of this fixture can take
        // them first): the property's link row gets the id of another document.
        var freeId = 1000 + Math.Max(
            await caseTemplateDb.Documents.MaxAsync(x => (int?)x.Id) ?? 0,
            await caseTemplateDb.DocumentProperties.MaxAsync(x => (int?)x.Id) ?? 0);

        // The decoy: another property's document, deployed to its worker, whose id is the link row id below.
        var otherDocument = await DocumentAsync(freeId, folder.Id, languageId);
        await LinkAsync(otherProperty.Id, otherWorker.SiteId);
        await new DocumentProperty { DocumentId = otherDocument.Id, PropertyId = otherProperty.Id }
            .Create(caseTemplateDb);
        await FolderPropertyAsync(folder.Id, otherProperty.Id);
        var otherDocumentsSite = new DocumentSite
        {
            DocumentId = otherDocument.Id, SdkSiteId = otherWorker.SiteId, PropertyId = otherProperty.Id
        };
        await otherDocumentsSite.Create(caseTemplateDb);

        // The property's own document, linked by a row whose id is the decoy's id.
        var propertysDocument = await DocumentAsync(freeId + 1, folder.Id, languageId);
        var link = new DocumentProperty { Id = freeId, DocumentId = propertysDocument.Id, PropertyId = property.Id };
        await link.Create(caseTemplateDb);
        await FolderPropertyAsync(folder.Id, property.Id);
        Assert.That(link.Id, Is.EqualTo(otherDocument.Id), "precondition: the link row id is another document's id");

        var result = await BackendConfigurationAssignmentWorkerServiceHelper.Create(new PropertyAssignWorkersModel
            {
                SiteId = newWorker.SiteId,
                Assignments = [new PropertyAssignmentWorkerModel { PropertyId = property.Id, IsChecked = true }]
            }, Core, ServiceCaller(ActorId, isAdmin: true), BackendConfigurationPnDbContext!, caseTemplateDb, null);

        Assert.That(result.Success, Is.True, result.Message);
        var liveSites = await caseTemplateDb.DocumentSites.AsNoTracking()
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => new { x.Id, x.DocumentId, x.SdkSiteId })
            .ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(liveSites.Any(x => x.DocumentId == propertysDocument.Id && x.SdkSiteId == newWorker.SiteId),
                Is.True, "the property's document is deployed to the newly assigned worker");
            Assert.That(liveSites.Any(x => x.Id == otherDocumentsSite.Id), Is.True,
                "the other document is not redeployed: its existing DocumentSite stays live");
        });
    }

    /// <summary>A live document with a name and no uploaded pdf: a deploy writes its DocumentSite rows, no SDK case.</summary>
    private async Task<Document> DocumentAsync(int id, int folderId, int languageId)
    {
        var caseTemplateDb = CaseTemplatePnDbContext!;
        var document = new Document
        {
            Id = id, FolderId = folderId, Status = true,
            StartAt = DateTime.UtcNow.Date, EndAt = DateTime.UtcNow.Date.AddYears(1)
        };
        await document.Create(caseTemplateDb);
        await new DocumentTranslation
        {
            DocumentId = document.Id, LanguageId = languageId, Name = $"Example document {id}", Description = ""
        }.Create(caseTemplateDb);
        await new DocumentUploadedData
        {
            DocumentId = document.Id, LanguageId = languageId, Extension = "pdf", Name = "", File = ""
        }.Create(caseTemplateDb);
        return document;
    }

    /// <summary>The document folder already exists on the property, so the deploy creates no SDK folder.</summary>
    private async Task FolderPropertyAsync(int folderId, int propertyId)
    {
        var sdkFolder = new SdkFolder { Name = $"Example folder {Guid.NewGuid():N}", Description = "" };
        await sdkFolder.Create(MicrotingDbContext!);
        await new FolderProperty { FolderId = folderId, PropertyId = propertyId, SdkFolderId = sdkFolder.Id }
            .Create(CaseTemplatePnDbContext!);
    }
}
