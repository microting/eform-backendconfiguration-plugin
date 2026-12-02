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


#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>The reports on the tail-bite Reports tab, one method per report card. Every report is for a tail-bite manager of the property.</summary>
public interface ITailBiteReportsService
{
    /// <summary>The <paramref name="months"/> (1..36) before today in Copenhagen: how often each risk factor was answered yes.</summary>
    Task<TailBiteFactorReport> FactorsAsync(int callerSiteId, int propertyId, int months);
}

public class TailBiteReportsService(BackendConfigurationPnDbContext db, ITailBiteAccess access, TimeProvider clock) : ITailBiteReportsService
{
    public Task<TailBiteFactorReport> FactorsAsync(int callerSiteId, int propertyId, int months)
        => throw new NotImplementedException();
}
