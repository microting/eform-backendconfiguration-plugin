// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Infrastructure.Models.TaskManagement;

using System.Collections.Generic;

public class WorkOrderCaseReadModel
{
    public int Id { get; set; }

    public int PropertyId { get; set; }

    public string AreaName { get; set; }

    public int AssignedSiteId { get; set; }

    public List<string> PictureNames { get; set; }

    public string Description { get; set; }

    public int? Priority { get; set; }

    public string Status { get; set; }

    public CaseStatusesEnum CaseStatusEnum { get; set; }

}