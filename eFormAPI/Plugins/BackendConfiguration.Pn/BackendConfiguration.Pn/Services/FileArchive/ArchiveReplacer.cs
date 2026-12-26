#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ArchiveAccess;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using static Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates;

namespace BackendConfiguration.Pn.Services.FileArchive;

/// <summary>
/// The archive file to replace is removed (the file or its stored content), or it moved folder twice while being
/// replaced. Nothing was written.
/// </summary>
public sealed class ArchiveFileUnavailableException() : Exception("archive file removed");

public interface IArchiveReplacer
{
    /// <summary>
    /// Replaces the content of archive file <paramref name="fileId"/> in place: the same <c>File</c> row (its id,
    /// folder, properties, tags and access) gets new stored content and <paramref name="documentDate"/>. The old
    /// object stays in storage. <paramref name="extension"/> must be the file's own. Throws
    /// <see cref="ArchiveFileUnavailableException"/> when the file is removed, before or during the replace, and
    /// <see cref="ArchiveFolderUnavailableException"/> when its folder is not live; nothing is written then.
    /// <para>
    /// <paramref name="inTransaction"/> runs inside the transaction, under the locks and before the writes. Returns
    /// false, with nothing committed, when inTransaction returns false (a second runner already did this cut-off). It
    /// may run more than once if the execution strategy retries, so it must not rely on entities loaded before.
    /// </para>
    /// </summary>
    Task<bool> ReplaceAsync(int fileId, Stream content, string extension, DateTime documentDate, int userId,
        Func<Task<bool>>? inTransaction = null, CancellationToken ct = default);
}

/// <summary>
/// Replaces an archive file's content in place, following <see cref="ArchiveFolderLock"/>'s protocol: folder lock
/// (shared), then the document lock, then the re-validation reads, then the writes. Today's archive delete takes no
/// lock, so every write is a conditional <c>ExecuteUpdate</c> on a live row: a concurrent delete is never undone.
/// </summary>
public sealed class ArchiveReplacer(BackendConfigurationPnDbContext dbContext, IArchiveStorage storage) : IArchiveReplacer
{
    public async Task<bool> ReplaceAsync(int fileId, Stream content, string extension, DateTime documentDate,
        int userId, Func<Task<bool>>? inTransaction = null, CancellationToken ct = default)
    {
        // Normalised as FileArchiver does: the extension ends up in the storage key.
        extension = new string(extension.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var current = await dbContext.Files.AsNoTracking()
            .Where(f => f.Id == fileId && f.WorkflowState != Removed)
            .Select(f => new
            {
                f.FolderId,
                Extension = f.UploadedData != null && f.UploadedData.WorkflowState != Removed
                    ? f.UploadedData.Extension
                    : null
            })
            .FirstOrDefaultAsync(ct);
        if (current?.Extension == null)
        {
            throw new ArchiveFileUnavailableException();
        }

        if (!string.Equals(current.Extension, extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Archive file {fileId} is a .{current.Extension}; it cannot be replaced by a .{extension}.",
                nameof(extension));
        }

        var folderId = await FolderOfAsync(current.FolderId);
        var staged = await StagedUpload.StageAsync(content, extension);
        await storage.PutAsync(staged.TempPath, FileArchiver.ObjectName(staged.Md5, extension));

        // A file moved since the read above is locked again under its new folder, once.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var rolledBack = await RunAsync(fileId, folderId, staged, documentDate.Date, userId, inTransaction, ct);
            if (rolledBack == null)
            {
                return true;
            }

            if (rolledBack.Result == Result.Declined)
            {
                return false;
            }

            folderId = rolledBack.FolderId;
        }

        throw new ArchiveFileUnavailableException();
    }

    private enum Result { Declined, Moved }

    /// <summary>
    /// Thrown inside the transaction so it is rolled back, never committed: the work declined, or the file moved to
    /// <see cref="FolderId"/>.
    /// </summary>
    private sealed class RollBack(Result result, int folderId = 0) : Exception
    {
        public Result Result { get; } = result;

        public int FolderId { get; } = folderId;
    }

    /// <summary>One attempt: null when replaced, else why it was rolled back.</summary>
    private async Task<RollBack?> RunAsync(int fileId, int folderId, StagedUpload staged, DateTime documentDate,
        int userId, Func<Task<bool>>? inTransaction, CancellationToken ct)
    {
        try
        {
            return await ArchiveTransaction.RunAsync(dbContext, async () =>
            {
                await ArchiveFolderLock.SharedAsync(dbContext, [folderId]);
                await ArchiveFolderLock.DocumentsExclusiveAsync(dbContext, [fileId]);

                var file = await dbContext.Files.AsNoTracking()
                    .Where(f => f.Id == fileId && f.WorkflowState != Removed)
                    .Select(f => new { f.FolderId })
                    .FirstOrDefaultAsync(ct);
                var uploadedId = await dbContext.UploadedDatas.AsNoTracking()
                    .Where(u => u.FileId == fileId && u.WorkflowState != Removed)
                    .Select(u => (int?)u.Id)
                    .FirstOrDefaultAsync(ct);
                if (file == null || uploadedId == null)
                {
                    throw new ArchiveFileUnavailableException();
                }

                var folders = await ArchiveFolderSnapshot.LoadAsync(dbContext);
                var liesIn = file.FolderId ?? folders.DefaultFolderId;
                if (liesIn != folderId)
                {
                    // Moved since the first read: the lock above is on the wrong folder.
                    throw new RollBack(Result.Moved, liesIn ?? 0);
                }

                if (folders.Find(folderId) == null)
                {
                    throw new ArchiveFolderUnavailableException();
                }

                if (inTransaction != null && !await inTransaction())
                {
                    dbContext.ChangeTracker.Clear();
                    throw new RollBack(Result.Declined);
                }

                var now = DateTime.UtcNow;
                var updated = await dbContext.UploadedDatas
                    .Where(u => u.Id == uploadedId && u.WorkflowState != Removed)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(u => u.Checksum, staged.Md5)
                        .SetProperty(u => u.FileName, staged.TempName)
                        .SetProperty(u => u.FileLocation, staged.TempPath)
                        .SetProperty(u => u.UpdatedAt, now)
                        .SetProperty(u => u.UpdatedByUserId, userId)
                        .SetProperty(u => u.Version, u => u.Version + 1), ct);
                if (updated == 0)
                {
                    // Removed after the re-read above (today's delete takes no lock).
                    throw new ArchiveFileUnavailableException();
                }

                var dated = await dbContext.Files
                    .Where(f => f.Id == fileId && f.WorkflowState != Removed)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(f => f.DocumentDate, documentDate)
                        .SetProperty(f => f.UpdatedAt, now)
                        .SetProperty(f => f.UpdatedByUserId, userId)
                        .SetProperty(f => f.Version, f => f.Version + 1), ct);
                if (dated == 0)
                {
                    throw new ArchiveFileUnavailableException();
                }

                await AddVersionsAsync(fileId, uploadedId.Value, ct);
                return (RollBack?)null;
            });
        }
        catch (RollBack rollBack)
        {
            dbContext.ChangeTracker.Clear();
            return rollBack;
        }
    }

    /// <summary>The version rows of the rows just written, as PnBase.Update would add them: every column of the re-read row.</summary>
    private async Task AddVersionsAsync(int fileId, int uploadedId, CancellationToken ct)
    {
        var uploaded = await dbContext.UploadedDatas.AsNoTracking().SingleAsync(u => u.Id == uploadedId, ct);
        dbContext.UploadedDataVersions.Add(new UploadedDataVersion
        {
            UploadedDataId = uploaded.Id, FileId = uploaded.FileId, Checksum = uploaded.Checksum,
            Extension = uploaded.Extension, UploaderType = uploaded.UploaderType,
            FileLocation = uploaded.FileLocation, FileName = uploaded.FileName, CreatedAt = uploaded.CreatedAt,
            UpdatedAt = uploaded.UpdatedAt, WorkflowState = uploaded.WorkflowState,
            CreatedByUserId = uploaded.CreatedByUserId, UpdatedByUserId = uploaded.UpdatedByUserId,
            Version = uploaded.Version
        });
        var file = await dbContext.Files.AsNoTracking().SingleAsync(f => f.Id == fileId, ct);
        dbContext.FileVersions.Add(new FileVersion
        {
            FileId = file.Id, FileName = file.FileName, FolderId = file.FolderId, DocumentDate = file.DocumentDate,
            DocumentDateState = file.DocumentDateState, OwnAccess = file.OwnAccess, CreatedAt = file.CreatedAt,
            UpdatedAt = file.UpdatedAt, WorkflowState = file.WorkflowState, CreatedByUserId = file.CreatedByUserId,
            UpdatedByUserId = file.UpdatedByUserId, Version = file.Version
        });
        await dbContext.SaveChangesAsync(ct);
    }

    /// <summary>The folder a file lies in: its own, or the default folder for a NULL FolderId (pre-10.0.59 rows).</summary>
    private async Task<int> FolderOfAsync(int? folderId) =>
        folderId ?? (await ArchiveFolderSnapshot.LoadAsync(dbContext)).DefaultFolderId
        ?? throw new ArchiveFolderUnavailableException();
}
