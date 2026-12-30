// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AssignmentWorker;

using System.Collections.Generic;

public class PropertyAssignWorkersModel
{
    public int SiteId { get; set; }

    public List<PropertyAssignmentWorkerModel> Assignments { get; set; }
        = [];

    public bool TimeRegistrationEnabled { get; set; }

    public bool TaskManagementEnabled { get; set; }
}