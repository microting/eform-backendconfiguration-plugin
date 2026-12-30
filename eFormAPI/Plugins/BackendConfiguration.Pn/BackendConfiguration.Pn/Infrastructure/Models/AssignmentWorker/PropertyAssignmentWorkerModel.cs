// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AssignmentWorker;

public class PropertyAssignmentWorkerModel
{
    public int PropertyId { get; set; }

    public bool IsChecked { get; set; }

    public bool IsLocked { get; set; }

    public int NUmberOfWorkOrderCasesAssigned { get; set; }

    public int NumberOfTasksAssigned { get; set; }
}