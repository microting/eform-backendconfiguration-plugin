// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
using System.Collections.Generic;
using JetBrains.Annotations;

namespace BackendConfiguration.Pn.Infrastructure.Models.TaskManagement;

using System;

public class TaskManagementFiltersModel
{
    public int? PropertyId { get; set; }

    public string? AreaName { get; set; }

    public string? CreatedBy { get; set; }

    public int? LastAssignedTo { get; set; }

    public List<int> Statuses { get; set; } = [];

    public DateTime? DateFrom { get; set; }

    public DateTime? DateTo { get; set; }

    public int? Priority { get; set; }

    public bool? Delayed { get; set; }
}