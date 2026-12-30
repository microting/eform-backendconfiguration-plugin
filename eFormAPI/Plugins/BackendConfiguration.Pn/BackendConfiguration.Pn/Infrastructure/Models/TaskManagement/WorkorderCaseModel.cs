// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.TaskManagement;

using System;
using System.Collections.Generic;


public class WorkorderCaseModel
{
    public int Id { get; set; }

    public DateTime CaseInitiated { get; set; }

    public string PropertyName { get; set; }

    public string AreaName { get; set; }

    public string CreatedByName { get; set; }

    public string CreatedByText { get; set; }

    public string LastAssignedTo { get; set; }

    public string Description { get; set; }

    public DateTime? LastUpdateDate { get; set; }

    public string LastUpdatedBy { get; set; }

    public string Status { get; set; }

    public int? ParentWorkorderCaseId { get; set; }

    public Guid? GroupId { get; set; }

    public int? Priority { get; set; }
    
    public List<string> PictureNames { get; set; }
}