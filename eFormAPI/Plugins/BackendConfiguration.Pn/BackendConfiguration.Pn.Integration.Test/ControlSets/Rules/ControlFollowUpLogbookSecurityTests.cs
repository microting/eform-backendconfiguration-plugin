#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Grpc.Logbook;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.GrpcServices;
using Google.Protobuf;
using global::Grpc.Core;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using EntryState = Microting.EformBackendConfigurationBase.Infrastructure.Const.LogbookEntryState;

/// <summary>
/// L3 hardening of the logbook entry RPCs: an upload is authorised before its bytes are read and its bytes must be the
/// declared image; client times are bounded; create, photo attach and submit of one entry are serialised; the create
/// marker cannot be evicted and an entry takes at most <see cref="LogbookEntrySteps.MaxPhotosPerEntry"/> photos.
/// </summary>
public partial class ControlFollowUpLogbookTests
{
    /// <summary>A stream of chunks that counts how many the RPC read.</summary>
    private sealed class CountingReader(IEnumerable<UploadEntryPhotoChunk> items) : IAsyncStreamReader<UploadEntryPhotoChunk>
    {
        private readonly Queue<UploadEntryPhotoChunk> _items = new(items);
        public int Reads { get; private set; }
        public UploadEntryPhotoChunk Current { get; private set; } = null!;

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (_items.Count == 0) return Task.FromResult(false);
            Reads++;
            Current = _items.Dequeue();
            return Task.FromResult(true);
        }
    }

    private static IEnumerable<UploadEntryPhotoChunk> Chunks(UploadEntryPhotoMeta meta, params byte[][] chunks) =>
        new[] { new UploadEntryPhotoChunk { Meta = meta } }
            .Concat(chunks.Select(c => new UploadEntryPhotoChunk { Chunk = ByteString.CopyFrom(c) }));

    private async Task<(StatusCode Status, int Reads)> GrpcUploadAsync(int callerSiteId, IEnumerable<UploadEntryPhotoChunk> chunks)
    {
        var reader = new CountingReader(chunks);
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(Task.FromResult(callerSiteId));
        var status = await StatusAsync(() => EntriesAsync(x =>
        {
            x.PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask;
            return new LogbookGrpcService(resolver, x).UploadEntryPhoto(reader, new AdhocCallContext());
        }));
        return (status, reader.Reads);
    }

    private async Task<(Logbook Logbook, string Key)> OpenEntryAsync(string name)
    {
        var logbook = await LogbookAsync(name, _propertyId);
        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3")));
        return (logbook, key);
    }

    private async Task<int> PhotoRowsAsync(int caseId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.FieldValues.CountAsync(x => x.CaseId == caseId && x.UploadedDataId != null);
    }

    // ------------------------------------------------------------------ 1. authorise before reading bytes

    [Test]
    public async Task Upload_StrangerOrNoCaller_RefusedAfterTheMetaChunk_NoByteRead()
    {
        var (logbook, key) = await OpenEntryAsync("Fremmed upload");
        var other = await SeedSiteAsync("Fremmed", _propertyId);
        var meta = new UploadEntryPhotoMeta
            { EntryKey = key, FieldId = logbook.FieldIds[PictureField], ContentType = "image/png", RequestId = "r" };

        var stranger = await GrpcUploadAsync(other, Chunks(meta, Png, Png));
        var nobody = await GrpcUploadAsync(0, Chunks(meta, Png, Png));

        Assert.That(stranger, Is.EqualTo((StatusCode.NotFound, 1)));
        Assert.That(nobody, Is.EqualTo((StatusCode.PermissionDenied, 1)));
    }

    [Test]
    public async Task Upload_PastTheCap_RefusedWhileStreaming()
    {
        var (logbook, key) = await OpenEntryAsync("Stor upload");
        var meta = new UploadEntryPhotoMeta
            { EntryKey = key, FieldId = logbook.FieldIds[PictureField], ContentType = "image/png" };
        var chunk = new byte[4 * 1024 * 1024];

        var (status, reads) = await GrpcUploadAsync(SiteId, Chunks(meta, chunk, chunk, chunk, chunk, chunk, chunk, chunk));

        Assert.That(status, Is.EqualTo(StatusCode.InvalidArgument));
        Assert.That(reads, Is.EqualTo(7), "meta + 6 chunks: the 6th passes 20 MB and is refused, the 7th is never read");
    }

    // ------------------------------------------------------------------ 2. the bytes are the declared image

    [Test]
    public async Task Upload_PngDeclaredAsJpeg_InvalidArgument_NothingStored()
    {
        var (logbook, key) = await OpenEntryAsync("Forkert type");
        var entry = await EntryAsync(key);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var uploads = await sdk.UploadedDatas.CountAsync();

        var status = await StatusAsync(() => EntriesAsync(x =>
        {
            x.PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask;
            return x.UploadPhotoAsync(SiteId, new UploadEntryPhotoMeta
            {
                EntryKey = key, FieldId = logbook.FieldIds[PictureField], ContentType = "image/jpeg"
            }, new MemoryStream(Png));
        }));

        Assert.That(status, Is.EqualTo(StatusCode.InvalidArgument));
        Assert.That(await sdk.UploadedDatas.CountAsync(), Is.EqualTo(uploads));
        Assert.That(await PhotoRowsAsync(entry.MicrotingSdkCaseId), Is.Zero);
    }

    // ------------------------------------------------------------------ 3. client times are bounded

    [Test]
    public async Task ClientTs_OutOfRange_InvalidArgument_FutureSubmitClampedToNow()
    {
        var logbook = await LogbookAsync("Ur", _propertyId);
        var early = Create(Key(), _propertyId, logbook, "3");
        early.ClientTsUnix = 1000;
        var late = Create(Key(), _propertyId, logbook, "3");
        late.ClientTsUnix = DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeSeconds();

        Assert.That(await StatusAsync(() => EntriesAsync(x => x.CreateAsync(SiteId, early))),
            Is.EqualTo(StatusCode.InvalidArgument));
        Assert.That(await StatusAsync(() => EntriesAsync(x => x.CreateAsync(SiteId, late))),
            Is.EqualTo(StatusCode.InvalidArgument));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.LogbookEntries.CountAsync(x => x.ClientKey == early.EntryKey || x.ClientKey == late.EntryKey),
                Is.Zero, "nothing written");
        }

        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3")));
        await EntriesAsync(x => x.SubmitAsync(SiteId, new SubmitLogbookEntryRequest
        {
            EntryKey = key, ClientTsUnix = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds()
        }));
        var entry = await EntryAsync(key);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var doneAt = await sdk.Cases.Where(x => x.Id == entry.MicrotingSdkCaseId).Select(x => x.DoneAt).SingleAsync();
        Assert.That(doneAt, Is.LessThanOrEqualTo(DateTime.UtcNow), "a clock ahead of the server is clamped to now");
    }

    // ------------------------------------------------------------------ 4. serialised per entry

    [Test]
    public async Task Upload_AuthorisedBeforeSubmit_AttachRefusedAfterIt()
    {
        var (logbook, key) = await OpenEntryAsync("Kapløb");
        var entry = await EntryAsync(key);

        var status = await StatusAsync(() => EntriesAsync(async x =>
        {
            x.PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask;
            var upload = await x.AuthorizeUploadAsync(SiteId, new UploadEntryPhotoMeta
            {
                EntryKey = key, FieldId = logbook.FieldIds[PictureField], ContentType = "image/png", RequestId = "r1"
            });
            await SubmitAsync(SiteId, key);
            return await x.StoreUploadAsync(upload, new MemoryStream(Png));
        }));

        Assert.That(status, Is.EqualTo(StatusCode.FailedPrecondition));
        Assert.That(await PhotoRowsAsync(entry.MicrotingSdkCaseId), Is.Zero, "no photo after the submit");
    }

    [Test]
    public async Task EntryLockHeld_SubmitAndAttachWait_ThenAborted()
    {
        var (logbook, key) = await OpenEntryAsync("Låst indgang");
        var entry = await EntryAsync(key);
        await using var holder = CreateFreshBackendConfigurationDbContext();
        var name = ComplianceNamedLocks.LogbookEntryLockNameFor(
            await ComplianceNamedLocks.DatabaseNameAsync(holder, CancellationToken.None), entry.Id);
        await holder.Database.OpenConnectionAsync();
        await holder.Database.ExecuteSqlRawAsync("SELECT GET_LOCK({0}, 0)", name);
        try
        {
            Assert.That(await StatusAsync(() => EntriesAsync(x =>
            {
                x.EntryLockTimeoutSeconds = 1;
                return x.SubmitAsync(SiteId, new SubmitLogbookEntryRequest { EntryKey = key });
            })), Is.EqualTo(StatusCode.Aborted));
            Assert.That(await StatusAsync(() => EntriesAsync(x =>
            {
                x.EntryLockTimeoutSeconds = 1;
                x.PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask;
                return x.UploadPhotoAsync(SiteId, new UploadEntryPhotoMeta
                {
                    EntryKey = key, FieldId = logbook.FieldIds[PictureField], ContentType = "image/png"
                }, new MemoryStream(Png));
            })), Is.EqualTo(StatusCode.Aborted));
        }
        finally
        {
            await holder.Database.ExecuteSqlRawAsync("SELECT RELEASE_LOCK({0})", name);
        }

        Assert.That((await EntryAsync(key)).State, Is.EqualTo(EntryState.Open));
        Assert.That(await PhotoRowsAsync(entry.MicrotingSdkCaseId), Is.Zero);
        Assert.That((await SubmitAsync(SiteId, key)).Replayed, Is.False, "free again once released");
    }

    // ------------------------------------------------------------------ 5. marker kept, photos capped

    [Test]
    public async Task PhotoCap_RefusesTheNextPhoto_AndTheCreateMarkerSurvivesEveryUpload()
    {
        var (logbook, key) = await OpenEntryAsync("Mange fotos");
        for (var i = 0; i < LogbookEntrySteps.MaxPhotosPerEntry; i++)
        {
            await UploadAsync(SiteId, key, logbook.FieldIds[PictureField], $"r{i}");
        }

        Assert.That(await StatusAsync(() => UploadAsync(SiteId, key, logbook.FieldIds[PictureField], "one-too-many")),
            Is.EqualTo(StatusCode.ResourceExhausted));
        Assert.That((await UploadAsync(SiteId, key, logbook.FieldIds[PictureField], "r0")).Replayed, Is.True,
            "every request_id still replays");
        var again = await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, _propertyId, logbook, "3")));
        Assert.That(again.Replayed, Is.True, "the create marker is not evicted by the uploads");
        Assert.That((await SubmitAsync(SiteId, key)).State, Is.EqualTo(Grpc.Logbook.LogbookEntryState.Submitted));
    }
}
