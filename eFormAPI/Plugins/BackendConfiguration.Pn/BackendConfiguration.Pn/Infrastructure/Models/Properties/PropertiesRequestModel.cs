// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Properties;

using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

public class PropertiesRequestModel : FilterAndSortModel
{
    public int PageIndex { get; set; }

    public int PageSize { get; set; }

    public int Offset { get; set; }
}