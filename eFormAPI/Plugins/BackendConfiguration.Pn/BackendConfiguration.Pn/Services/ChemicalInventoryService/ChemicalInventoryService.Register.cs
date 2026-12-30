// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Models.Chemicals;

/// <summary>Register-wide reads: any caller with View on at least one property (Plan A decision 2).</summary>
public partial class ChemicalInventoryService
{
    private const int MaxSdsFileNameLength = 100;

    public async Task<IReadOnlyList<ChemicalRegisterEntryModel>> LookupBarcodeAsync(ChemicalCaller caller, string barcode)
    {
        await permissions.RequireViewOnAnyPropertyAsync(caller).ConfigureAwait(false);
        return await register.LookupBarcodeAsync(barcode).ConfigureAwait(false);
    }

    public async Task<ChemicalRegisterPageModel> SearchRegisterAsync(ChemicalCaller caller, string query, int page, int pageSize)
    {
        await permissions.RequireViewOnAnyPropertyAsync(caller).ConfigureAwait(false);
        return await register.SearchAsync(query, page, pageSize).ConfigureAwait(false);
    }

    public Task<byte[]> GetSdsPdfAsync(ChemicalCaller caller, string fileName) =>
        GetRegisterPdfAsync(caller, fileName, "an", "SDS", register.FindSdsFileNameAsync,
            name => chemicalBase.DownloadSdsAsync(name));

    public Task<byte[]> GetLabelPdfAsync(ChemicalCaller caller, string fileName) =>
        GetRegisterPdfAsync(caller, fileName, "a", "label", register.FindLabelFileNameAsync,
            name => chemicalBase.DownloadLabelAsync(name));

    /// <summary>
    /// The one download path of register PDFs: name validation, "only names the register knows" (<paramref name="find"/>
    /// returns the stored spelling, or null) and the proxied download. Path separators, "." and control characters
    /// never pass the name check.
    /// </summary>
    private async Task<byte[]> GetRegisterPdfAsync(ChemicalCaller caller, string fileName, string article, string what,
        Func<string, Task<string>> find, Func<string, Task<byte[]>> download)
    {
        await permissions.RequireViewOnAnyPropertyAsync(caller).ConfigureAwait(false);
        var name = fileName?.Trim() ?? string.Empty;
        if (name.Length > MaxSdsFileNameLength
            || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new ArgumentException($"That is not {article} {what} file name.");
        }

        // Only names the register knows: the backend is not an open proxy to chemicalbase.
        // A blank name or the md5 of an empty upload means "no document" and is never found.
        // The stored spelling is forwarded, never the caller's.
        var stored = await find(name).ConfigureAwait(false)
                     ?? throw new ChemicalNotFoundException($"The register has no {what} named '{name}'.");

        // null = 404 at chemicalbase; an empty 200 body is no PDF either.
        var pdf = await download(stored).ConfigureAwait(false);
        return pdf is { Length: > 0 }
            ? pdf
            : throw new ChemicalNotFoundException($"chemicalbase has no {what} named '{stored}'.");
    }
}
