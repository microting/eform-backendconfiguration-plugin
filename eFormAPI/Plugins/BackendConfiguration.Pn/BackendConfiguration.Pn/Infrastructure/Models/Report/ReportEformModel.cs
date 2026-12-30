// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.Report;

public class ReportEformModel
{
    public List<ReportEformGroupModel> GroupEform { get; set; } = [];

    public string FromDate { get; set; }

    public string ToDate { get; set; }

    public string GroupTagName { get; set; }

    public List<string> NameTagsInEndPage { get; set; } = [];
}

public class ReportEformGroupModel
{
    public int CheckListId { get; set; }

    public string CheckListName { get; set; }

    public List<ReportImages> ImageNames { get; set; } = [];

    public List<KeyValuePair<int, string>> ItemHeaders { get; set; } = [];

    public List<ReportEformItemModel> Items { get; set; } = [];
}

public class ReportImages
{
    public string GeoLink { get; set; }

    public string ImageName { get; set; }

    public string Label { get; set; }

    public int CaseId { get; set; }
}