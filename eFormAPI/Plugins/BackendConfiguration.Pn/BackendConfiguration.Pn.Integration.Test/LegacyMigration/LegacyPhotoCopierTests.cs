#nullable enable

namespace BackendConfiguration.Pn.Integration.Test.LegacyMigration;

using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class LegacyPhotoCopierTests : TestBaseSetup
{
    private static readonly byte[] Bytes = [1, 2, 3, 4, 5, 6, 7, 8];

    // Core.StartSqlOnly brings the SDK schema up to the package's model; the seeded
    // 420_SDK.sql alone lags it (UploadedData.OriginalFileLocation), so use the core's context.
    private Microting.eForm.Infrastructure.MicrotingDbContext? sdk;

    private async Task<Microting.eForm.Infrastructure.MicrotingDbContext> SdkAsync() =>
        sdk ??= (await GetCore()).DbContextHelper.GetDbContext();

    [TearDown]
    public async Task DisposeSdk()
    {
        if (sdk != null)
        {
            await sdk.DisposeAsync();
            sdk = null;
        }
    }

    private async Task<SdkUploadedData> SeedLegacyAsync(string extension, FakeAdhocPhotoStorage storage,
        bool original, bool big)
    {
        var legacy = new SdkUploadedData
        {
            Checksum = "abc123checksum",
            FileName = "legacy.jpg",
            FileLocation = "",
            Extension = extension,
        };
        await legacy.Create(await SdkAsync());
        if (original)
        {
            await storage.PutAsync($"{legacy.Id}_{legacy.Checksum}{extension}", new MemoryStream(Bytes));
        }

        if (big)
        {
            await storage.PutAsync($"{legacy.Id}_700_{legacy.Checksum}{extension}", new MemoryStream(Bytes));
        }

        return legacy;
    }

    private static async Task<byte[]> ReadAsync(FakeAdhocPhotoStorage storage, string key)
    {
        using var ms = new MemoryStream();
        await (await storage.GetAsync(key)).CopyToAsync(ms);
        return ms.ToArray();
    }

    [Test]
    public async Task CopiesTheOriginalKey_ToANewUploadedData()
    {
        var storage = new FakeAdhocPhotoStorage();
        var legacy = await SeedLegacyAsync(".jpg", storage, original: true, big: false);
        var before = await (await SdkAsync()).UploadedDatas.AsNoTracking().FirstAsync(u => u.Id == legacy.Id);

        var copied = await new LegacyPhotoCopier(await SdkAsync(), storage).CopyAsync(legacy.Id);

        Assert.That(copied, Is.Not.Null);
        Assert.That(copied!.UploadedDataId, Is.Not.EqualTo(legacy.Id));
        Assert.That(copied.FileName, Does.StartWith($"{copied.UploadedDataId}_"));
        Assert.That(await ReadAsync(storage, copied.FileName), Is.EqualTo(Bytes));
        var created = await (await SdkAsync()).UploadedDatas.AsNoTracking().FirstAsync(u => u.Id == copied.UploadedDataId);
        Assert.That(created.FileName, Is.EqualTo(copied.FileName));
        Assert.That(created.Extension, Is.EqualTo(".jpg"));

        var after = await (await SdkAsync()).UploadedDatas.AsNoTracking().FirstAsync(u => u.Id == legacy.Id);
        Assert.That(after.FileName, Is.EqualTo(before.FileName));
        Assert.That(after.Checksum, Is.EqualTo(before.Checksum));
        Assert.That(after.Extension, Is.EqualTo(before.Extension));
        Assert.That(after.UpdatedAt, Is.EqualTo(before.UpdatedAt));
        Assert.That(after.Version, Is.EqualTo(before.Version));
    }

    [Test]
    public async Task OriginalMissing_FallsBackTo700()
    {
        var storage = new FakeAdhocPhotoStorage();
        var legacy = await SeedLegacyAsync(".jpg", storage, original: false, big: true);

        var copied = await new LegacyPhotoCopier(await SdkAsync(), storage).CopyAsync(legacy.Id);

        Assert.That(copied, Is.Not.Null);
        Assert.That(await ReadAsync(storage, copied!.FileName), Is.EqualTo(Bytes));
    }

    [Test]
    public async Task BothMissing_ReturnsNull_WithReason()
    {
        var storage = new FakeAdhocPhotoStorage();
        var legacy = await SeedLegacyAsync(".jpg", storage, original: false, big: false);
        var countBefore = await (await SdkAsync()).UploadedDatas.CountAsync();
        var sut = new LegacyPhotoCopier(await SdkAsync(), storage);

        var copied = await sut.CopyAsync(legacy.Id);

        Assert.That(copied, Is.Null);
        Assert.That(sut.LastFailureReason, Does.Contain(legacy.Id.ToString()));
        Assert.That(await (await SdkAsync()).UploadedDatas.CountAsync(), Is.EqualTo(countBefore));
        Assert.That(storage.PutCount, Is.EqualTo(0));
    }

    [TestCase(".jpg", "image/jpeg")]
    [TestCase(".png", "image/png")]
    public async Task ContentType_FromExtension(string extension, string expected)
    {
        var storage = new FakeAdhocPhotoStorage();
        var legacy = await SeedLegacyAsync(extension, storage, original: true, big: false);

        var copied = await new LegacyPhotoCopier(await SdkAsync(), storage).CopyAsync(legacy.Id);

        Assert.That(copied!.ContentType, Is.EqualTo(expected));
        Assert.That(copied.FileName, Does.EndWith(extension));
    }
}
