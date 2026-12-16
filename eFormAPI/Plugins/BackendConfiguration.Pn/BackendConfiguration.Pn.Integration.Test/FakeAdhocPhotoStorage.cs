using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// In-memory <see cref="IAdhocPhotoStorage"/> test double. There is no S3 (or
/// MinIO) available in this repo's local/CI test environment (confirmed: no
/// S3-related container in the dotnet-core-pr.yml workflow, and the
/// Testcontainers-seeded 420_SDK.sql fixture ships <c>s3Enabled=false</c>
/// with placeholder credentials), so exercising
/// <c>BackendConfigurationAdhocService.SavePhoto</c>/<c>GetPhoto</c> against
/// the real SDK Core's S3 client would fail outside a fully-configured
/// deployment. <see cref="IAdhocPhotoStorage"/> is the seam that lets these
/// tests verify the actual round-trip (bytes in, same bytes back out) plus
/// the authorization/row-reconciliation logic around it, without a real
/// bucket. <see cref="S3AdhocPhotoStorage"/> (production) still calls the exact
/// same <c>Core.PutFileToS3Storage</c>/<c>GetFileFromS3Storage</c> methods
/// <c>EventsGrpcService.UploadPhoto</c> uses.
/// </summary>
public class FakeAdhocPhotoStorage : IAdhocPhotoStorage
{
    private readonly ConcurrentDictionary<string, byte[]> _blobs = new();
    private int _putCount;

    /// <summary>How many blobs were written (an idempotent replay must not write another).</summary>
    public int PutCount => _putCount;

    /// <summary>When set, every <see cref="PutAsync"/> throws it (storage write failure).</summary>
    public System.Exception? PutFailure { get; set; }

    /// <summary>When set, <see cref="GetAsync"/> throws it for every key (a non-not-found error).</summary>
    public System.Exception? GetFailure { get; set; }

    public Task PutAsync(string fileName, Stream content)
    {
        if (PutFailure != null)
        {
            throw PutFailure;
        }

        System.Threading.Interlocked.Increment(ref _putCount);
        using var ms = new MemoryStream();
        content.CopyTo(ms);
        _blobs[fileName] = ms.ToArray();
        return Task.CompletedTask;
    }

    public Task<Stream> GetAsync(string fileName)
    {
        if (GetFailure != null)
        {
            throw GetFailure;
        }

        if (!_blobs.TryGetValue(fileName, out var bytes))
        {
            throw new FileNotFoundException($"No fake-stored blob for '{fileName}'.", fileName);
        }

        return Task.FromResult<Stream>(new MemoryStream(bytes));
    }
}
