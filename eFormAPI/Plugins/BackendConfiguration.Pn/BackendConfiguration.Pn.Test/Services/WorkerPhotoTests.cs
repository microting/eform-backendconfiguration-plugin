#nullable enable
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>N7: which files the worker photo upload stores, and the name it stores them under.</summary>
[TestFixture]
public class WorkerPhotoTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00];

    [TestCase("image/jpeg")]
    [TestCase("IMAGE/JPEG")]
    public void IsValid_AJpeg(string contentType) =>
        Assert.That(ComplianceWorkerPhotoService.IsValid(Jpeg, contentType), Is.True);

    [Test]
    public void IsValid_RefusesAPng()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D];
        Assert.Multiple(() =>
        {
            Assert.That(ComplianceWorkerPhotoService.IsValid(png, "image/png"), Is.False);
            Assert.That(ComplianceWorkerPhotoService.IsValid(png, "image/jpeg"), Is.False, "the bytes must be a JPEG");
        });
    }

    [TestCase("application/pdf")]
    [TestCase("")]
    [TestCase(null)]
    public void IsValid_RefusesAnotherType(string? contentType) =>
        Assert.That(ComplianceWorkerPhotoService.IsValid(Jpeg, contentType), Is.False);

    [Test]
    public void IsValid_RefusesEmptyShortAndOversize() =>
        Assert.Multiple(() =>
        {
            Assert.That(ComplianceWorkerPhotoService.IsValid(null, "image/jpeg"), Is.False);
            Assert.That(ComplianceWorkerPhotoService.IsValid([], "image/jpeg"), Is.False);
            Assert.That(ComplianceWorkerPhotoService.IsValid([0xFF, 0xD8], "image/jpeg"), Is.False);
            var atLimit = new byte[ComplianceWorkerPhotoService.MaxBytes];
            Jpeg.CopyTo(atLimit, 0);
            Assert.That(ComplianceWorkerPhotoService.IsValid(atLimit, "image/jpeg"), Is.True, "5 MB is allowed");
            var over = new byte[ComplianceWorkerPhotoService.MaxBytes + 1];
            Jpeg.CopyTo(over, 0);
            Assert.That(ComplianceWorkerPhotoService.IsValid(over, "image/jpeg"), Is.False);
        });

    [Test]
    public void FileName_CarriesTheSiteAndIsNewPerUpload()
    {
        var first = ComplianceWorkerPhotoService.FileName(42);
        var second = ComplianceWorkerPhotoService.FileName(42);
        Assert.Multiple(() =>
        {
            Assert.That(first, Does.Match("^worker-photo-42-[0-9a-f]{32}\\.jpg$"));
            Assert.That(second, Is.Not.EqualTo(first));
        });
    }
}
