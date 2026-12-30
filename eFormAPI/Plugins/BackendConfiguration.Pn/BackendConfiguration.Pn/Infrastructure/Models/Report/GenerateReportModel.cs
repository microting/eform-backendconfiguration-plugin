// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.Report;

public class GenerateReportModel
{
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public List<int> TagIds { get; set; } = [];
    public string Type { get; set; }
}