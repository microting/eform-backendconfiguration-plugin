// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.Report;

public class OldReportEformModel
{
    public int CheckListId { get; set; }

    public string CheckListName { get; set; }

    public string FromDate { get; set; }

    public string ToDate { get; set; }

    public string TableName { get; set; }

    public List<string> DescriptionBlocks { get; set; } = [];

    public List<KeyValuePair<List<string>, List<string>>> ImageNames { get; set; } = [];

    public List<KeyValuePair<int, string>> ItemHeaders { get; set; } = [];

    public List<ReportEformItemModel> Items { get; set; } = [];

    public List<ReportEformPostModel> Posts { get; set; } = [];

    public ReportEformTextHeaderModel TextHeaders { get; set; }

    public List<string> NameTagsInEndPage { get; set; } = [];
}