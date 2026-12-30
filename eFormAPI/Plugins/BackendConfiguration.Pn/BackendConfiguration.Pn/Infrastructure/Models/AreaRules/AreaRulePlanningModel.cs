// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

using System;
using System.Collections.Generic;

public class AreaRulePlanningModel
{
    public int? Id { get; set; }

    public int RuleId { get; set; }

    public bool Status { get; set; }

    public bool ServerStatus { get; set; }

    public bool SendNotifications { get; set; }

    public DateTime StartDate { get; set; }

    // bool to check if start date is custom or not and default should be false
    public bool UseStartDateAsStartOfPeriod { get; set; } = false;

    public int PropertyId { get; set; }

    public AreaRuleTypePlanningModel TypeSpecificFields { get; set; }

    public List<AreaRuleAssignedSitesModel> AssignedSites { get; set; }
        = [];

    public bool ComplianceEnabled { get; set; }
}