/*
The MIT License (MIT)
Copyright (c) 2007 - 2026 Microting A/S
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:
The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System.Collections.Generic;
using System.Threading.Tasks;

/// <summary>Display names for ids stored on chemical rows.</summary>
public interface IChemicalNameDirectory
{
    /// <summary>"First Last" per eForm user id; unknown ids and 0 are left out.</summary>
    Task<IReadOnlyDictionary<int, string>> UserNamesAsync(IEnumerable<int> userIds);

    /// <summary>SDK Site.Name per SDK site id (the worker ids of ChemicalWorkerPermission).</summary>
    Task<IReadOnlyDictionary<int, string>> WorkerNamesAsync(IEnumerable<int> sdkSiteIds);

    /// <summary>
    /// The SDK site ids that are no longer listed (MED-delete B: resigned more than five years ago,
    /// <see cref="Infrastructure.Helpers.ResignedWorkerRetention"/>). Lists drop them; names still resolve.
    /// </summary>
    Task<IReadOnlySet<int>> UnlistedWorkerIdsAsync(IEnumerable<int> sdkSiteIds) =>
        Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
}
