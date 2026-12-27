#nullable enable
using System.IO;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Logbook;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.SdkCases;
using Grpc.Core;

namespace BackendConfiguration.Pn.Services.GrpcServices;

/// <summary>
/// gRPC adapter of the Compliance (ny) logbooks (L3, logbook.proto). It resolves the calling worker and reads the
/// photo stream; the work, the switch gate (UNIMPLEMENTED while off) and the access hook are
/// <see cref="LogbookEntryService"/>'s. No <c>[Authorize]</c>, as <see cref="AdhocGrpcService"/>: a token-less caller
/// has no worker, so the site resolver answers before any work.
/// </summary>
public class LogbookGrpcService(IGrpcSiteResolver siteResolver, LogbookEntryService entries)
    : LogbookGrpc.LogbookGrpcBase
{
    public override async Task<ListLogbooksResponse> ListLogbooks(ListLogbooksRequest request,
        ServerCallContext context)
    {
        var siteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        var languageId = siteId > 0 ? await siteResolver.GetSiteLanguageIdAsync(siteId).ConfigureAwait(false) : null;
        return await entries.ListAsync(siteId, languageId, request.PropertyId, context.CancellationToken)
            .ConfigureAwait(false);
    }

    public override async Task<LogbookEntryResponse> CreateLogbookEntry(CreateLogbookEntryRequest request,
        ServerCallContext context) =>
        await entries.CreateAsync(await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false), request,
            context.CancellationToken).ConfigureAwait(false);

    public override async Task<LogbookEntryResponse> SubmitLogbookEntry(SubmitLogbookEntryRequest request,
        ServerCallContext context) =>
        await entries.SubmitAsync(await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false), request,
            context.CancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The meta chunk first, authorised before any byte is read; then the bytes, refused as soon as they pass the
    /// cap of Events.UploadPhoto.
    /// </summary>
    public override async Task<UploadEntryPhotoResponse> UploadEntryPhoto(
        IAsyncStreamReader<UploadEntryPhotoChunk> requestStream, ServerCallContext context)
    {
        if (!await requestStream.MoveNext(context.CancellationToken).ConfigureAwait(false)
            || requestStream.Current.KindCase != UploadEntryPhotoChunk.KindOneofCase.Meta)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                "The first UploadEntryPhotoChunk must carry the meta oneof variant."));
        }

        // Every check that needs no image byte runs before the first byte chunk is read.
        var upload = await entries.AuthorizeUploadAsync(await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false),
            requestStream.Current.Meta, context.CancellationToken).ConfigureAwait(false);
        if (upload.Replay != null)
        {
            return upload.Replay;
        }

        await using var bytes = new MemoryStream();
        while (await requestStream.MoveNext(context.CancellationToken).ConfigureAwait(false))
        {
            var chunk = requestStream.Current;
            if (chunk.KindCase != UploadEntryPhotoChunk.KindOneofCase.Chunk)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument,
                    "Only the first UploadEntryPhotoChunk may carry meta."));
            }

            if (bytes.Length + chunk.Chunk.Length > SdkCasePhotoStorage.MaxPhotoBytes)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument,
                    $"Photo exceeds {SdkCasePhotoStorage.MaxPhotoBytes / (1024 * 1024)} MB limit."));
            }

            chunk.Chunk.WriteTo(bytes);
        }

        return await entries.StoreUploadAsync(upload, bytes, context.CancellationToken).ConfigureAwait(false);
    }
}
