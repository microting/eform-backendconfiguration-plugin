#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;

/// <summary>Part 4b's files in the app: a ShowPdf field's SOP, and a photo or signature sent to a field.</summary>
public abstract partial class ControlFollowUpTestBase
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary>A small PDF holding <paramref name="text"/>.</summary>
    protected static byte[] PdfBytes(string text) => Encoding.ASCII.GetBytes("%PDF-1.4\n" + text + "\n%%EOF");

    /// <summary>
    /// The template's SOP service as DI builds it, with an in-memory store instead of the SDK's bucket (as
    /// <c>ControlFollowUpTemplateTests</c>): files are kept by stored name ("&lt;hash&gt;.pdf").
    /// </summary>
    protected async Task<(ComplianceTemplateSopService Sut, ConcurrentDictionary<string, byte[]> Stored)> SopStoreAsync()
    {
        var stored = new ConcurrentDictionary<string, byte[]>();
        var core = await RequestAsync((IEFormCoreService x) => Task.FromResult(x));
        var sut = new ComplianceTemplateSopService(CreateFreshBackendConfigurationDbContext(), core)
        {
            StorageEnabledAsync = _ => Task.FromResult(true),
            PutFileAsync = async (_, path, name) => stored[name] = await File.ReadAllBytesAsync(path),
            GetFileAsync = (_, name) => Task.FromResult<Stream>(new MemoryStream(stored[name]))
        };
        return (sut, stored);
    }

    /// <summary>A number as the wire writes an id.</summary>
    protected static string InvariantDigits(long number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>The form (root CheckListId) of the round's case.</summary>
    protected async Task<int> RootOfAsync(SeededRound round)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.Cases.Where(x => x.Id == round.CaseId).Select(x => x.CheckListId!.Value).SingleAsync();
    }

    /// <summary>
    /// The app uploads a one-pixel PNG to the round's case into photo <paramref name="slot"/>, sent to
    /// <paramref name="fieldId"/>. The app takes the next free slot; an upload to a taken slot replaces its photo.
    /// </summary>
    protected async Task<UploadPhotoResponse> UploadPhotoAsync(SeededRound round, int fieldId, int slot = 0) =>
        await (await EventsSutAsync(SiteId)).UploadPhoto(new ChunkReader(
        [
            new UploadPhotoChunk
            {
                Meta = new UploadPhotoMeta
                {
                    EventId = InvariantDigits(round.TaskId), Slot = slot,
                    ContentType = "image/png", ClientTsUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    ComplianceId = round.ComplianceId, MicrotingSdkCaseId = round.CaseId, FieldId = fieldId
                }
            },
            new UploadPhotoChunk { Chunk = ByteString.CopyFrom(OnePixelPng) }
        ]), new AdhocCallContext());

    /// <summary>The text UploadPhoto refuses a field id with that is no Picture field of the case's form.</summary>
    protected async Task<string> NotAPictureFieldTextAsync(SeededRound round, int fieldId) =>
        $"meta.FieldId {fieldId} is not a Picture field on case {round.CaseId}'s checklist tree " +
        $"(root CheckListId={await RootOfAsync(round)}).";

    private sealed class ChunkReader(IEnumerable<UploadPhotoChunk> items) : global::Grpc.Core.IAsyncStreamReader<UploadPhotoChunk>
    {
        private readonly Queue<UploadPhotoChunk> _items = new(items);
        public UploadPhotoChunk Current { get; private set; } = null!;

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (_items.Count == 0) return Task.FromResult(false);
            Current = _items.Dequeue();
            return Task.FromResult(true);
        }
    }
}
