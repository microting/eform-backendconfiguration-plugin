// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System.IO;
using System.Threading.Tasks;

/// <summary>
/// Thin seam around adhoc photo byte storage - S3 through the SDK Core
/// (<c>Core.PutFileToS3Storage</c>/<c>Core.GetFileFromS3Storage</c>, the
/// same calls <c>EventsGrpcService.UploadPhoto</c> makes), or local disk when
/// <c>s3Enabled</c> is false. <c>Core</c> is a
/// concrete SDK type with no public S3 test double and non-virtual members,
/// so it cannot be substituted directly; this interface is the mockable
/// boundary that lets <c>BackendConfigurationAdhocService</c>'s photo methods
/// be unit-tested without a real S3 bucket (there is neither S3 nor a MinIO
/// container in this repo's local or CI test environment - confirmed via the
/// dotnet-core-pr.yml workflow and the Testcontainers-seeded 420_SDK.sql
/// fixture, which ships <c>s3Enabled=false</c> with placeholder credentials),
/// while <see cref="S3AdhocPhotoStorage"/> still calls the exact same Core
/// methods in production. <see cref="AdhocPhotoStorage"/> (the registered
/// implementation) picks it or <see cref="LocalAdhocPhotoStorage"/> per call
/// by <c>s3Enabled</c>.
/// </summary>
public interface IAdhocPhotoStorage
{
    Task PutAsync(string fileName, Stream content);

    Task<Stream> GetAsync(string fileName);
}
