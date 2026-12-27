// Nullable annotations off, as in EventsGrpcService.cs where this code lived.
#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using ImageMagick;
using Microsoft.Extensions.Logging;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

namespace BackendConfiguration.Pn.Services.SdkCases;

/// <summary>
/// The storage half of a worker's photo upload, as <c>EventsGrpcService.UploadPhoto</c> always did it: the SDK
/// <c>UploadedData</c> row, the original and the 300/700 px thumbnails in storage. Extracted (L3) so a logbook entry's
/// photo is stored the same way. Binding the upload to a case is the caller's.
/// </summary>
internal static class SdkCasePhotoStorage
{
    /// <summary>The upload size cap of a worker photo.</summary>
    internal const int MaxPhotoBytes = 20 * 1024 * 1024;

    /// <summary>
    /// The content type's storage extension (no dot): "jpg" or "png"; null for any other type.
    /// </summary>
    internal static string ExtensionOf(string contentType) => contentType switch
    {
        "image/jpeg" or "image/jpg" => "jpg",
        "image/png" => "png",
        _ => null
    };

    /// <summary>The longest side a logbook photo may have (pixels).</summary>
    internal const uint MaxImageSide = 12_000;

    /// <summary>The most pixels a logbook photo may have (width × height).</summary>
    internal const ulong MaxImagePixels = 60_000_000;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Whether the bytes start with the signature of the extension's format (JPEG SOI, PNG signature).</summary>
    internal static bool HasSignatureOf(ReadOnlySpan<byte> bytes, string extension) => extension switch
    {
        "jpg" => bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,
        "png" => bytes.Length >= PngSignature.Length && bytes[..PngSignature.Length].SequenceEqual(PngSignature),
        _ => false
    };

    /// <summary>Read settings that let ImageMagick decode only the declared format.</summary>
    internal static MagickReadSettings PinnedReadSettings(string extension) => new()
    {
        Format = extension == "png" ? MagickFormat.Png : MagickFormat.Jpeg
    };

    /// <summary>
    /// The reason the logbook path refuses a photo, or null: the bytes must carry the declared format's signature
    /// and its header (read with the decoder pinned to that format, without decoding the pixels) must give a size
    /// within <see cref="MaxImageSide"/> and <see cref="MaxImagePixels"/>. Per call, not ImageMagick's process-wide
    /// <c>ResourceLimits</c>, so the Events and other photo paths keep their behaviour.
    /// </summary>
    internal static string RefusalOf(byte[] bytes, string extension)
    {
        if (!HasSignatureOf(bytes, extension))
        {
            return "The photo's bytes do not match its content_type.";
        }

        try
        {
            var info = new MagickImageInfo(bytes, PinnedReadSettings(extension));
            if (info.Width == 0 || info.Height == 0)
            {
                return "The photo has no size.";
            }

            return info.Width > MaxImageSide || info.Height > MaxImageSide
                   || (ulong)info.Width * info.Height > MaxImagePixels
                ? $"The photo exceeds {MaxImageSide} px a side or {MaxImagePixels} pixels."
                : null;
        }
        catch (MagickException)
        {
            return "The photo is not a readable image of its content_type.";
        }
    }

    /// <summary>
    /// Stores the bytes of <paramref name="ms"/> (from its start) under a new <c>UploadedData</c> row and returns the
    /// row. <paramref name="putFile"/> writes one object to storage.
    /// </summary>
    internal static async Task<SdkUploadedData> PutAsync(eFormCore.Core core,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext, MemoryStream ms, string extension,
        Func<eFormCore.Core, Stream, string, Task> putFile, ILogger logger, MagickReadSettings readSettings = null)
    {
        // 5. Compute checksum + create UploadedData row + write to S3.
        // Order matches TaskManagementService.CreateTask: create
        // UploadedData first to get its Id, then build the filename,
        // then upload. The Update() at the end commits the FileName
        // back so reads can locate the bytes.
        string checksum;
        using (var md5 = MD5.Create())
        {
            checksum = BitConverter.ToString(await md5.ComputeHashAsync(ms).ConfigureAwait(false))
                .Replace("-", string.Empty)
                .ToLowerInvariant();
        }
        ms.Position = 0;

        // FileLocation mirrors angular's intermediate-file path shape
        // (EFormFilesController.AddNewImage line 282/298:
        //     Path.Combine(Path.GetTempPath(), "cases-temp-files",
        //                  $"{DateTime.Now.Ticks}.{ext}")
        // ). Mobile is S3-only — no local file is materialised — but
        // the column is populated with the same string shape so the
        // parity harness sees identical UploadedDatas.FileLocation
        // metadata. The path is column metadata only; nothing on the
        // mobile read path inspects it as a filesystem location.
        var fileLocation = Path.Combine(
            Path.GetTempPath(),
            "cases-temp-files",
            $"{DateTime.Now.Ticks}.{extension}");

        // FileName is written in two phases to mirror angular line 297 + 302
        // (EFormFilesController.AddNewImage):
        //   phase 1 (Create): FileName = $"{hash}.{ext}"
        //   phase 2 (Update): FileName = $"{Id}_{FileName}"
        // The initial UploadedDataVersions row therefore carries the
        // hash-only form, the second version carries "<id>_<hash>.<ext>".
        // Both versions are visible to the parity harness; matching the
        // two-phase shape collapses the column-level divergence on
        // UploadedDataVersions.
        var uploadedData = new SdkUploadedData
        {
            Checksum = checksum,
            FileName = $"{checksum}.{extension}",
            FileLocation = fileLocation,
            // Stored WITH leading dot (".png" / ".jpg") to match the
            // SDK + plugin thumbnail-URL template convention
            // ($"{Id}_700_{Checksum}{Extension}"). See the contract block
            // at the top of this method for the full rationale.
            // FileName / fileLocation above keep the explicit "." literal
            // because they use the local `extension` variable (no dot),
            // not uploadedData.Extension.
            Extension = $".{extension}"
        };
        await uploadedData.Create(sdkDbContext).ConfigureAwait(false);

        var fileName = $"{uploadedData.Id}_{uploadedData.FileName}";
        uploadedData.FileName = fileName;
        await uploadedData.Update(sdkDbContext).ConfigureAwait(false);

        // Materialise bytes once: AWS SDK v4 sets AutoCloseStream=true on
        // PutObjectRequest, so each PutFileToS3Storage call disposes the
        // stream it receives. We re-use the bytes for the original + both
        // thumbnails by handing each upload a fresh MemoryStream over the
        // same byte[] (mirrors BackendConfigurationTaskManagementService.cs:530-534).
        ms.Position = 0;
        var photoBytes = ms.ToArray();

        using (var originalMs = new MemoryStream(photoBytes))
        {
            await putFile(core, originalMs, fileName).ConfigureAwait(false);
        }

        // Thumbnail generation for raster images, SDK parity. Best-effort:
        // any failure here is logged but does NOT throw, so the FieldValue /
        // envelope writes below still run. The original photo is already on
        // S3 + UploadedData row persisted, so a thumbnail failure means
        // consumers fall back to the original (acceptable degradation) — far
        // better than orphaning the row by short-circuiting the rest of the
        // handler. (uploadedData.Extension is normalized to ".jpg"/".png"
        // by the earlier content-type switch + ".{ext}" stored form, so we
        // only check those two literal values.)
        //
        // Thumbnail templates intentionally have NO dot literal because
        // uploadedData.Extension already carries the leading "." — this
        // matches BackendConfigurationTaskManagementService.cs:526-527 and
        // the consumer-side URL template
        // ($"{Id}_700_{Checksum}{Extension}") that SDK + plugin clients
        // build to fetch our thumbnails.
        if (uploadedData.Extension is ".jpg" or ".png")
        {
            var smallFilename = $"{uploadedData.Id}_300_{uploadedData.Checksum}{uploadedData.Extension}";
            var bigFilename = $"{uploadedData.Id}_700_{uploadedData.Checksum}{uploadedData.Extension}";

            async Task WriteResizedAsync(uint targetWidth, string targetFilename)
            {
                // A caller's settings pin the decoder (the logbook path); without them as Events always did.
                using var image = readSettings == null ? new MagickImage(photoBytes) : new MagickImage(photoBytes, readSettings);
                image.AutoOrient();
                if (image.Width == 0 || image.Height == 0) return;
                var ratio = image.Height / (decimal)image.Width;
                var newHeight = Math.Max(1u, (uint)Math.Round(ratio * targetWidth));
                image.Resize(targetWidth, newHeight);
                image.Crop(targetWidth, newHeight);    // SDK parity — Resize may round; Crop pins exact dims
                using var resizedMs = new MemoryStream();
                await image.WriteAsync(resizedMs).ConfigureAwait(false);
                resizedMs.Position = 0;
                await putFile(core, resizedMs, targetFilename).ConfigureAwait(false);
            }

            try
            {
                await WriteResizedAsync(300, smallFilename).ConfigureAwait(false);
                await WriteResizedAsync(700, bigFilename).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Thumbnail generation failed for UploadedData {Id}; original photo persisted, consumers will fall back to it",
                    uploadedData.Id);
            }
        }

        return uploadedData;
    }
}
