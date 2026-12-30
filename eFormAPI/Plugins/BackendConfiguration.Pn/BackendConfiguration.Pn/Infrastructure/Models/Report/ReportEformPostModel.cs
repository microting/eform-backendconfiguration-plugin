// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.Report;

public class ReportEformPostModel
{
    public int PostId { get; set; }
    public int CaseId { get; set; }
    public string Comment { get; set; }

    public List<string> SentTo { get; set; }
        = [];

    public List<string> SentToTags { get; set; }
        = [];

    public DateTime? PostDate { get; set; }
}