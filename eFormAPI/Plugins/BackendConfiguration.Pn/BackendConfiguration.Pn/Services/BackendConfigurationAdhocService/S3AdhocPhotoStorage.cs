// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System.IO;
using System.Threading.Tasks;
using Microting.eFormApi.BasePn.Abstractions;

/// <summary>
/// S3-backed <see cref="IAdhocPhotoStorage"/> - delegates straight to the
/// SDK Core, the same <c>PutFileToS3Storage</c>/<c>GetFileFromS3Storage</c>
/// path <c>EventsGrpcService.UploadPhoto</c> uses. Picked by
/// <see cref="AdhocPhotoStorage"/> when <c>s3Enabled</c> is true.
/// </summary>
public class S3AdhocPhotoStorage(IEFormCoreService coreHelper) : IAdhocPhotoStorage
{
    public async Task PutAsync(string fileName, Stream content)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await core.PutFileToS3Storage(content, fileName).ConfigureAwait(false);
    }

    public async Task<Stream> GetAsync(string fileName)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var response = await core.GetFileFromS3Storage(fileName).ConfigureAwait(false);
        return response.ResponseStream;
    }
}
