// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;

public class ChemicalBaseClient(HttpClient httpClient, IOptions<ChemicalBaseOptions> options) : IChemicalBaseClient
{
    internal const string SdsPath = "api/chemicals-pn/get-pdf-file";

    internal const string LabelPath = "api/chemicals-pn/get-label-file";

    public Task<byte[]> DownloadSdsAsync(string fileName, CancellationToken cancellationToken = default) =>
        DownloadAsync(SdsPath, "SDS", fileName, cancellationToken);

    public Task<byte[]> DownloadLabelAsync(string fileName, CancellationToken cancellationToken = default) =>
        DownloadAsync(LabelPath, "label", fileName, cancellationToken);

    private async Task<byte[]> DownloadAsync(string path, string what, string fileName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        // BaseUrl comes from options, so the client does not depend on HttpClient.BaseAddress being set.
        var baseUri = new Uri(options.Value.BaseUrl.TrimEnd('/') + "/");
        var requestUri = new Uri(baseUri, $"{path}?fileName={Uri.EscapeDataString(fileName)}");
        var timeout = options.Value.SdsDownloadTimeout;

        // The client bounds its own wait, whatever HttpClient.Timeout the registration sets.
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            using var response = await httpClient.SendAsync(request, timeoutSource.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new ChemicalUnavailableException(
                    $"chemicalbase answered {(int)response.StatusCode} for {what} {fileName}.");
            }

            return await response.Content.ReadAsByteArrayAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new ChemicalUnavailableException("chemicalbase is unreachable.", e);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            // Our own timeout or HttpClient.Timeout - never the caller's cancellation, which propagates.
            throw new ChemicalUnavailableException($"chemicalbase did not answer within {timeout}.", e);
        }
    }
}
