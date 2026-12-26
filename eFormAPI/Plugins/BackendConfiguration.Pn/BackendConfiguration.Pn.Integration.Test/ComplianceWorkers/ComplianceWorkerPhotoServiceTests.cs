#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using WorkerProfile = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.WorkerProfile;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere" › Billede (N7): upload, read and remove through the real
/// <see cref="AdhocPhotoStorage"/> (the CI fixture has s3Enabled=false, so the bytes land on local disk, the same
/// branch every photo test of the plugin runs). The workers are made on the old page, so they start without a profile.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceWorkerPhotoServiceTests : LederWorkerTestBase
{
    private static readonly byte[] Photo = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
    private static readonly byte[] OtherPhoto = [0xFF, 0xD8, 0xFF, 0xE1, 9, 8, 7];

    private ComplianceWorkersService Workers()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        return new ComplianceWorkersService(AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), localization);
    }

    private ComplianceWorkerPhotoService Sut() =>
        new(Workers(), new AdhocPhotoStorage(LederTestData.CoreHelper(Core)), BackendConfigurationPnDbContext!,
            ServiceCaller(ActorId, isAdmin: true));

    private Task<WorkerProfile?> ProfileAsync(int siteId) =>
        BackendConfigurationPnDbContext!.WorkerProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.SiteId == siteId);

    private async Task<Worker> WorkerOnAPropertyAsync()
    {
        var property = await PropertyAsync();
        var worker = await CreateWorkerAsync();
        await LinkAsync(property.Id, worker.SiteId);
        return worker;
    }

    private static async Task<ComplianceRequestException> RefusalAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (ComplianceRequestException e)
        {
            return e;
        }

        Assert.Fail("expected a refusal");
        throw new InvalidOperationException();
    }

    [Test]
    public async Task Upload_OfAWorkerMadeOnTheOldPage_WritesItsProfileWithInitials_AndReadsBack()
    {
        var worker = await WorkerOnAPropertyAsync();
        Assert.That(await ProfileAsync(worker.SiteId), Is.Null, "a worker from the old page has no profile yet");

        var uploaded = await Sut().UploadAsync(worker.SiteId, Photo, "image/jpeg");

        Assert.That(uploaded.Success, Is.True, uploaded.Message);
        var profile = await ProfileAsync(worker.SiteId);
        var row = (await Workers().IndexAsync(new WorkerListRequest())).Model.Rows.Single(x => x.SiteId == worker.SiteId);
        Assert.Multiple(async () =>
        {
            Assert.That(profile!.PhotoKey, Does.StartWith($"worker-photo-{worker.SiteId}-").And.EndWith(".jpg"));
            Assert.That(uploaded.Model.PhotoKey, Is.EqualTo(profile.PhotoKey));
            Assert.That(profile.Initials, Has.Length.EqualTo(3), "the first save in the view gives initials");
            Assert.That(await Sut().ReadAsync(worker.SiteId), Is.EqualTo(Photo));
            Assert.That(row.PhotoKey, Is.EqualTo(profile.PhotoKey), "the list row carries the key");
        });
    }

    [Test]
    public async Task Upload_Again_GivesANewKey_AndTheNewBytes()
    {
        var worker = await WorkerOnAPropertyAsync();
        var first = (await Sut().UploadAsync(worker.SiteId, Photo, "image/jpeg")).Model.PhotoKey;

        var second = (await Sut().UploadAsync(worker.SiteId, OtherPhoto, "image/jpeg")).Model.PhotoKey;

        Assert.Multiple(async () =>
        {
            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That((await ProfileAsync(worker.SiteId))!.PhotoKey, Is.EqualTo(second));
            Assert.That(await Sut().ReadAsync(worker.SiteId), Is.EqualTo(OtherPhoto));
        });
    }

    [Test]
    public async Task Remove_ClearsTheKey_ThenReadIsNotFound_AndASecondRemoveSucceeds()
    {
        var worker = await WorkerOnAPropertyAsync();
        await Sut().UploadAsync(worker.SiteId, Photo, "image/jpeg");

        var removed = await Sut().RemoveAsync(worker.SiteId);

        Assert.That(removed.Success, Is.True, removed.Message);
        var profile = await ProfileAsync(worker.SiteId);
        var refusal = await RefusalAsync(() => Sut().ReadAsync(worker.SiteId));
        var again = await Sut().RemoveAsync(worker.SiteId);
        var row = (await Workers().IndexAsync(new WorkerListRequest())).Model.Rows.Single(x => x.SiteId == worker.SiteId);
        Assert.Multiple(() =>
        {
            Assert.That(profile!.PhotoKey, Is.Null);
            Assert.That(profile.Initials, Has.Length.EqualTo(3), "the profile itself stays");
            Assert.That(refusal.StatusCode, Is.EqualTo(404));
            Assert.That(refusal.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.PhotoNotFound }));
            Assert.That(again.Success, Is.True, "no photo is already the result");
            Assert.That(row.PhotoKey, Is.Null);
        });
    }

    [Test]
    public async Task Remove_OfAWorkerWithoutAProfile_WritesNoProfile()
    {
        var worker = await WorkerOnAPropertyAsync();

        var removed = await Sut().RemoveAsync(worker.SiteId);

        Assert.That(removed.Success, Is.True, removed.Message);
        Assert.That(await ProfileAsync(worker.SiteId), Is.Null);
    }

    [TestCase("image/png")]
    [TestCase("application/pdf")]
    public async Task Upload_OfAnotherType_IsRefused_AndStoresNothing(string contentType)
    {
        var worker = await WorkerOnAPropertyAsync();

        var refusal = await RefusalAsync(() => Sut().UploadAsync(worker.SiteId, Photo, contentType));

        Assert.That(refusal.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.PhotoInvalid }));
        Assert.That(await ProfileAsync(worker.SiteId), Is.Null);
    }

    [Test]
    public async Task Upload_OfBytesThatAreNotAJpeg_OrNone_IsRefused_AndStoresNothing()
    {
        var worker = await WorkerOnAPropertyAsync();

        var notJpeg = await RefusalAsync(() => Sut().UploadAsync(worker.SiteId, [0x89, 0x50, 0x4E, 0x47], "image/jpeg"));
        var empty = await RefusalAsync(() => Sut().UploadAsync(worker.SiteId, [], "image/jpeg"));

        Assert.Multiple(async () =>
        {
            Assert.That(notJpeg.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.PhotoInvalid }));
            Assert.That(empty.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.PhotoInvalid }));
            Assert.That(await ProfileAsync(worker.SiteId), Is.Null);
        });
    }

    [Test]
    public async Task Upload_OfAResignedWorker_IsRefused()
    {
        var worker = await WorkerOnAPropertyAsync();
        var resigned = await Workers().ResignAsync(worker.SiteId,
            new WorkerResignModel { ResignedAt = new DateOnly(2026, 11, 30) });
        Assert.That(resigned.Success, Is.True, resigned.Message);

        var refusal = await RefusalAsync(() => Sut().UploadAsync(worker.SiteId, Photo, "image/jpeg"));

        Assert.Multiple(async () =>
        {
            Assert.That(refusal.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.NotFound }));
            Assert.That((await ProfileAsync(worker.SiteId))!.PhotoKey, Is.Null);
        });
    }

    [Test]
    public async Task Read_OfAnUnknownSite_IsNotFound()
    {
        var refusal = await RefusalAsync(() => Sut().ReadAsync(int.MaxValue));

        Assert.That(refusal.StatusCode, Is.EqualTo(404));
    }
}
