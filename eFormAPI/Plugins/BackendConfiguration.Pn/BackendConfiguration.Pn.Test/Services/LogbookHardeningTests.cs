#nullable enable
using System;
using System.Buffers.Binary;
using System.Linq;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.SdkCases;
using Grpc.Core;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>L3 hardening: client-time bounds, the photo checks of the logbook path and the create marker.</summary>
[TestFixture]
public class LogbookHardeningTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    private static long Unix(DateTime at) => new DateTimeOffset(at).ToUnixTimeSeconds();

    /// <summary>A 1×1 PNG.</summary>
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Test]
    public void ClientTime_ZeroIsNotSent_PastIsKept_NearFutureIsClampedToNow()
    {
        Assert.That(LogbookEntrySteps.ClientTime(0, Now, "ts"), Is.Null);
        Assert.That(LogbookEntrySteps.ClientTime(Unix(Now.AddHours(-3)), Now, "ts"), Is.EqualTo(Now.AddHours(-3)));
        Assert.That(LogbookEntrySteps.ClientTime(Unix(Now.AddHours(5)), Now, "ts"), Is.EqualTo(Now));
    }

    [TestCase(-1L)]
    [TestCase(1000L)]
    [TestCase(long.MaxValue)]
    public void ClientTime_OutOfRange_InvalidArgument(long ts)
    {
        var e = Assert.Throws<RpcException>(() => LogbookEntrySteps.ClientTime(ts, Now, "client_ts_unix"))!;
        Assert.That(e.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
    }

    [Test]
    public void ClientTime_MoreThanADayAhead_InvalidArgument()
    {
        Assert.Throws<RpcException>(() => LogbookEntrySteps.ClientTime(Unix(Now.AddDays(1).AddMinutes(1)), Now, "ts"));
        Assert.That(LogbookEntrySteps.ClientTime(Unix(Now.AddDays(1)), Now, "ts"), Is.EqualTo(Now));
    }

    [Test]
    public void RefusalOf_AcceptsARealPng_RefusesItAsJpeg_AndRefusesGarbage()
    {
        Assert.That(SdkCasePhotoStorage.RefusalOf(Png, "png"), Is.Null);
        Assert.That(SdkCasePhotoStorage.RefusalOf(Png, "jpg"), Is.Not.Null);
        Assert.That(SdkCasePhotoStorage.RefusalOf([0xFF, 0xD8, 0xFF, 0x00, 0x01], "jpg"), Is.Not.Null,
            "a JPEG signature on bytes that are no JPEG");
        Assert.That(SdkCasePhotoStorage.RefusalOf("<svg/>"u8.ToArray(), "png"), Is.Not.Null);
    }

    [Test]
    public void RefusalOf_HeaderBeyondTheSizeLimits_Refused()
    {
        Assert.That(SdkCasePhotoStorage.RefusalOf(PngOfSize(SdkCasePhotoStorage.MaxImageSide + 1, 10), "png"),
            Is.Not.Null);
        Assert.That(SdkCasePhotoStorage.RefusalOf(PngOfSize(10_000, 10_000), "png"), Is.Not.Null,
            "100 Mpx passes the side limit, not the pixel limit");
    }

    [Test]
    public void CreateMarker_SurvivesAFullRequestWindow_AndKeepsTheEnvelope()
    {
        var envelope = new SdkCaseEnvelope { LogbookCreatedKey = "entry-1" };
        for (var i = 0; i < SdkCaseEnvelopes.MaxAppliedRequests * 2; i++)
        {
            SdkCaseEnvelopes.AddAppliedRequest(envelope, $"r{i}", LogbookEntrySteps.UploadOperation, "1");
        }

        var stored = SdkCaseEnvelopes.TryParse(SdkCaseEnvelopes.SerializeOrEmpty(envelope))!;
        Assert.That(stored.LogbookCreatedKey, Is.EqualTo("entry-1"));
        Assert.That(stored.AppliedRequests, Has.Count.EqualTo(SdkCaseEnvelopes.MaxAppliedRequests));
        Assert.That(SdkCaseEnvelopes.SerializeOrEmpty(new SdkCaseEnvelope { LogbookCreatedKey = "k" }),
            Is.Not.Empty, "the marker alone keeps the envelope");
        Assert.That(SdkCaseEnvelopes.SerializeOrEmpty(new SdkCaseEnvelope()), Is.Empty, "an event's empty case as before");
    }

    /// <summary>A PNG signature and a valid IHDR chunk of the given size (no pixel data: only the header is read).</summary>
    private static byte[] PngOfSize(uint width, uint height)
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // truecolour
        var typeAndData = "IHDR"u8.ToArray().Concat(ihdr).ToArray();
        var chunk = new byte[4 + typeAndData.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, 13);
        typeAndData.CopyTo(chunk, 4);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4 + typeAndData.Length), Crc32(typeAndData));
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        return signature.Concat(chunk).ToArray();
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
