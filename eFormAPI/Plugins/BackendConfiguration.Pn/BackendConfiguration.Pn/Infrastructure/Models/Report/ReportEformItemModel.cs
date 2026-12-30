// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.Report;

public class ReportEformItemModel
{
    public int Id { get; set; }
    public int ItemId { get; set; }
    public DateTime? MicrotingSdkCaseDoneAt { get; set; }
    public DateTime ServerTime { get; set; }
    public int MicrotingSdkCaseId { get; set; }
    public int eFormId { get; set; }
    public string ItemName { get; set; }
    public string ItemDescription { get; set; }
    public string DoneBy { get; set; } // worker name
    public string EmployeeNo { get; set; }
    public int PostsCount { get; set; }
    public int ImagesCount { get; set; }
    public string PropertyName { get; set; }
    public List<KeyValuePair<string, string>> CaseFields { get; set; } = [];
}