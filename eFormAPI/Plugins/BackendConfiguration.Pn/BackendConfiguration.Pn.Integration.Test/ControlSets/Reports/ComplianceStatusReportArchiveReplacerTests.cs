#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Security.Cryptography;
using System.Text;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Services.ArchiveAccess;
using BackendConfiguration.Pn.Services.BackendConfigurationFilesService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationFileTagsService;
using BackendConfiguration.Pn.Services.FileArchive;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// <see cref="ArchiveReplacer"/> (p4s6): an archive file's content replaced in place, and the two orders in which a
/// concurrent delete can land (Review Focus 4). Today's archive delete takes no lock, so the replace must never bring
/// a removed row back.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportArchiveReplacerTests : ComplianceStatusReportTestBase
{
    private static readonly DateTime FirstDate = new(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime NewDate = new(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc);

    private int _folderId;

    [SetUp]
    public async Task SeedFolder() => _folderId = await SeedArchiveFolderAsync("Kontrolrapporter");

    private static MemoryStream Bytes(string text) => new(Encoding.ASCII.GetBytes(text));

    private static string Md5(string text) =>
        Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(text))).ToLowerInvariant();

    private async Task<int> ArchiveAsync(string text)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await new FileArchiver(db, Storage).ArchiveAsync(Bytes(text), "Kontrolrapport 2026", "pdf",
            [PropertyId], [], _folderId, FirstDate, DocumentDateState.Approved, 1);
    }

    /// <summary>Every column of the file's rows and the count of their version rows, as the database has them now.</summary>
    private async Task<string> StateAsync(int fileId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var file = await db.Files.AsNoTracking().SingleAsync(x => x.Id == fileId);
        var uploaded = await db.UploadedDatas.AsNoTracking().SingleAsync(x => x.FileId == fileId);
        var fileVersions = await db.FileVersions.CountAsync(x => x.FileId == fileId);
        var uploadedVersions = await db.UploadedDataVersions.CountAsync(x => x.UploadedDataId == uploaded.Id);
        return string.Join("|", file.WorkflowState, file.Version, file.DocumentDate, file.UpdatedByUserId,
            file.FolderId, uploaded.WorkflowState, uploaded.Version, uploaded.Checksum, uploaded.FileName,
            uploaded.FileLocation, uploaded.UpdatedByUserId, fileVersions, uploadedVersions);
    }

    private Task<IBackendConfigurationLocalizationService> LocalizerAsync() =>
        RequestAsync((IBackendConfigurationLocalizationService x) => Task.FromResult(x));

    /// <summary>Today's archive service, as an admin, on <paramref name="db"/>.</summary>
    private async Task<BackendConfigurationFilesService> FilesServiceAsync(
        Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext db)
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(1);
        return new BackendConfigurationFilesService(NullLogger<BackendConfigurationTagsService>.Instance,
            await LocalizerAsync(), db, user, new FileArchiver(db, Storage), BaseDbContext,
            new FixedArchiveAccess(ArchiveTestData.Admin, db));
    }

    [Test]
    public async Task Replace_KeepsFileId_UpdatesUploadedData_WritesVersion_OldObjectKept_DownloadServesNew()
    {
        var fileId = await ArchiveAsync("%PDF-1 januar");
        await using var before = CreateFreshBackendConfigurationDbContext();
        var oldUploaded = await before.UploadedDatas.AsNoTracking().SingleAsync(x => x.FileId == fileId);
        var oldFile = await before.Files.AsNoTracking().SingleAsync(x => x.Id == fileId);
        var filesBefore = await before.Files.CountAsync();

        await using var db = CreateFreshBackendConfigurationDbContext();
        var replaced = await new ArchiveReplacer(db, Storage).ReplaceAsync(fileId, Bytes("%PDF-2 marts"), "pdf",
            NewDate, 7);

        Assert.That(replaced, Is.True);
        await using var after = CreateFreshBackendConfigurationDbContext();
        var file = await after.Files.AsNoTracking().Include(x => x.PropertyFiles).SingleAsync(x => x.Id == fileId);
        var uploaded = await after.UploadedDatas.AsNoTracking().SingleAsync(x => x.FileId == fileId);
        var uploadedVersion = await after.UploadedDataVersions.AsNoTracking()
            .Where(x => x.UploadedDataId == uploaded.Id).OrderByDescending(x => x.Version).FirstAsync();
        var fileVersion = await after.FileVersions.AsNoTracking()
            .Where(x => x.FileId == fileId).OrderByDescending(x => x.Version).FirstAsync();
        Assert.Multiple(() =>
        {
            Assert.That(after.Files.Count(), Is.EqualTo(filesBefore), "no new file");
            Assert.That(uploaded.Id, Is.EqualTo(oldUploaded.Id), "the same UploadedData row");
            Assert.That(uploaded.Checksum, Is.EqualTo(Md5("%PDF-2 marts")));
            Assert.That(uploaded.FileName, Is.Not.EqualTo(oldUploaded.FileName));
            Assert.That(uploaded.FileLocation, Is.Not.EqualTo(oldUploaded.FileLocation));
            Assert.That(uploaded.Version, Is.EqualTo(oldUploaded.Version + 1));
            Assert.That(uploaded.UpdatedByUserId, Is.EqualTo(7));
            Assert.That(uploaded.CreatedByUserId, Is.EqualTo(oldUploaded.CreatedByUserId));
            Assert.That(uploaded.Extension, Is.EqualTo("pdf"));
            Assert.That((uploadedVersion.Version, uploadedVersion.Checksum, uploadedVersion.FileName,
                    uploadedVersion.UpdatedByUserId, uploadedVersion.FileId),
                Is.EqualTo((uploaded.Version, uploaded.Checksum, uploaded.FileName, 7, fileId)));

            Assert.That(file.DocumentDate, Is.EqualTo(NewDate.Date));
            Assert.That(file.DocumentDateState, Is.EqualTo(DocumentDateState.Approved));
            Assert.That(file.UpdatedByUserId, Is.EqualTo(7));
            Assert.That(file.Version, Is.EqualTo(oldFile.Version + 1));
            Assert.That((file.FileName, file.FolderId, file.CreatedByUserId),
                Is.EqualTo((oldFile.FileName, oldFile.FolderId, oldFile.CreatedByUserId)));
            Assert.That(file.PropertyFiles.Select(x => (x.PropertyId, x.WorkflowState)),
                Is.EqualTo(new[] { (PropertyId, Constants.WorkflowStates.Created) }));
            Assert.That((fileVersion.Version, fileVersion.DocumentDate, fileVersion.UpdatedByUserId),
                Is.EqualTo((file.Version, file.DocumentDate, 7)));
        });

        await using (var old = await Storage.GetAsync(FileArchiver.ObjectName(oldUploaded.Checksum, "pdf")))
        {
            Assert.That(old, Is.Not.Null, "the old object stays in storage");
        }

        // get-file/{id}, as "Åbn i Arkivet" downloads it, serves the new content.
        await using var serve = CreateFreshBackendConfigurationDbContext();
        var controller = new FilesController(await FilesServiceAsync(serve), await LocalizerAsync(),
            NullLogger<FilesController>.Instance, Storage);
        var result = await controller.GetLoginPageImage(fileId) as FileStreamResult;
        Assert.That(result, Is.Not.Null);
        await using var served = new MemoryStream();
        await result!.FileStream.CopyToAsync(served);
        await result.FileStream.DisposeAsync();
        Assert.That(Encoding.ASCII.GetString(served.ToArray()), Is.EqualTo("%PDF-2 marts"));
    }

    /// <summary>
    /// Review Focus 4, first order: today's FilesService.Delete (no lock, no transaction) commits after the replace's
    /// upload and before its transaction. The replace re-reads the file under its locks, writes nothing and throws.
    /// </summary>
    [Test]
    public async Task Replace_FileDeletedAfterUpload_Throws_NothingWritten()
    {
        var fileId = await ArchiveAsync("%PDF-1 januar");
        await using var deleteDb = CreateFreshBackendConfigurationDbContext();
        string? stateAfterDelete = null;
        var storage = new DeletingStorage(Storage, async () =>
        {
            var deleted = await (await FilesServiceAsync(deleteDb)).Delete(fileId);
            Assert.That(deleted.Success, Is.True, deleted.Message);
            stateAfterDelete = await StateAsync(fileId);
        });
        var callbackRan = false;

        await using var db = CreateFreshBackendConfigurationDbContext();
        var replacer = new ArchiveReplacer(db, storage);
        await Assert.ThatAsync(() => replacer.ReplaceAsync(fileId,
            Bytes("%PDF-2 marts"), "pdf", NewDate, 7, () =>
            {
                callbackRan = true;
                return Task.FromResult(true);
            }), Throws.TypeOf<ArchiveFileUnavailableException>());

        Assert.That(storage.Puts, Is.EqualTo(1), "the delete ran inside the upload");
        Assert.That(callbackRan, Is.False, "refused before the caller's work");
        Assert.That(await StateAsync(fileId), Is.EqualTo(stateAfterDelete), "the replace wrote nothing");
        await using var check = CreateFreshBackendConfigurationDbContext();
        var uploaded = await check.UploadedDatas.AsNoTracking().SingleAsync(x => x.FileId == fileId);
        var file = await check.Files.AsNoTracking().SingleAsync(x => x.Id == fileId);
        Assert.Multiple(() =>
        {
            Assert.That(file.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
            Assert.That(uploaded.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
            Assert.That(uploaded.Checksum, Is.EqualTo(Md5("%PDF-1 januar")), "the old content stays");
            Assert.That(uploaded.UpdatedByUserId, Is.EqualTo(1), "the delete's write, not the replace's");
            Assert.That(file.DocumentDate, Is.EqualTo(FirstDate.Date));
            Assert.That(file.UpdatedByUserId, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Review Focus 4, second order: the UploadedData row is removed between the replace's re-read and its write (a hook
    /// in inTransaction, on another connection). The conditional ExecuteUpdate hits no row, the replace throws, and the
    /// row stays removed.
    /// </summary>
    [Test]
    public async Task Replace_NeverRevivesARemovedUploadedData()
    {
        var fileId = await ArchiveAsync("%PDF-1 januar");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var replacer = new ArchiveReplacer(db, Storage);
        string? stateAfterRemoval = null;

        await Assert.ThatAsync(() => replacer.ReplaceAsync(fileId,
            Bytes("%PDF-2 marts"), "pdf", NewDate, 7, async () =>
            {
                // Another connection, autocommit, as today's delete writes: UploadedData carries no lock here.
                await using var other = CreateFreshBackendConfigurationDbContext();
                await other.UploadedDatas.Where(x => x.FileId == fileId).ExecuteUpdateAsync(x => x
                    .SetProperty(u => u.WorkflowState, Constants.WorkflowStates.Removed)
                    .SetProperty(u => u.UpdatedByUserId, 3));
                stateAfterRemoval = await StateAsync(fileId);
                return true;
            }), Throws.TypeOf<ArchiveFileUnavailableException>());

        Assert.That(stateAfterRemoval, Is.Not.Null, "the hook ran");
        Assert.That(await StateAsync(fileId), Is.EqualTo(stateAfterRemoval), "nothing of the replace committed");
        await using var check = CreateFreshBackendConfigurationDbContext();
        var uploaded = await check.UploadedDatas.AsNoTracking().SingleAsync(x => x.FileId == fileId);
        Assert.Multiple(() =>
        {
            Assert.That(uploaded.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed), "never revived");
            Assert.That(uploaded.Checksum, Is.EqualTo(Md5("%PDF-1 januar")));
            Assert.That(uploaded.UpdatedByUserId, Is.EqualTo(3));
        });
    }

    [Test]
    public async Task Replace_FolderRemoved_Throws_NothingWritten()
    {
        var fileId = await ArchiveAsync("%PDF-1 januar");
        await using (var remove = CreateFreshBackendConfigurationDbContext())
        {
            await remove.ArchiveFolders.Where(x => x.Id == _folderId)
                .ExecuteUpdateAsync(x => x.SetProperty(f => f.WorkflowState, Constants.WorkflowStates.Removed));
        }

        var state = await StateAsync(fileId);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var callbackRan = false;

        await Assert.ThatAsync(() => new ArchiveReplacer(db, Storage).ReplaceAsync(
            fileId, Bytes("%PDF-2 marts"), "pdf", NewDate, 7, () =>
            {
                callbackRan = true;
                return Task.FromResult(true);
            }), Throws.TypeOf<ArchiveFolderUnavailableException>());

        Assert.That(callbackRan, Is.False);
        Assert.That(await StateAsync(fileId), Is.EqualTo(state));
    }

    /// <summary>The caller's work declines (a second runner did this cut-off): its own write is rolled back too.</summary>
    [Test]
    public async Task Replace_InTransactionFalse_RollsBack_ReturnsFalse()
    {
        var fileId = await ArchiveAsync("%PDF-1 januar");
        var state = await StateAsync(fileId);
        await using var db = CreateFreshBackendConfigurationDbContext();

        var replaced = await new ArchiveReplacer(db, Storage).ReplaceAsync(fileId, Bytes("%PDF-2 marts"), "pdf",
            NewDate, 7, async () =>
            {
                // A write inside the transaction, as the monthly run's conditional file-row update is.
                await db.Files.Where(x => x.Id == fileId)
                    .ExecuteUpdateAsync(x => x.SetProperty(f => f.FileName, "skrevet i transaktionen"));
                return false;
            });

        Assert.That(replaced, Is.False);
        Assert.That(await StateAsync(fileId), Is.EqualTo(state));
        await using var check = CreateFreshBackendConfigurationDbContext();
        Assert.That(await check.Files.Where(x => x.Id == fileId).Select(x => x.FileName).SingleAsync(),
            Is.EqualTo("Kontrolrapport 2026"), "rolled back, not committed");
    }

    [Test]
    public async Task Replace_OtherExtension_Refused()
    {
        var fileId = await ArchiveAsync("%PDF-1 januar");
        await using var db = CreateFreshBackendConfigurationDbContext();
        await Assert.ThatAsync(() => new ArchiveReplacer(db, Storage).ReplaceAsync(fileId,
            Bytes("png"), "png", NewDate, 7), Throws.TypeOf<ArgumentException>());
    }

    /// <summary>The fixture's storage; after each upload it runs <paramref name="afterPut"/> before returning.</summary>
    private sealed class DeletingStorage(IArchiveStorage inner, Func<Task> afterPut) : IArchiveStorage
    {
        public int Puts { get; private set; }

        public async Task PutAsync(string localPath, string objectName)
        {
            await inner.PutAsync(localPath, objectName);
            Puts++;
            await afterPut();
        }

        public Task<Stream?> GetAsync(string objectName) => inner.GetAsync(objectName);
    }
}
