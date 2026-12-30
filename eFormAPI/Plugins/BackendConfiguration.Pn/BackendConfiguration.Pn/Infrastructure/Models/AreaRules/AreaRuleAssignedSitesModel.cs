// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

public class AreaRuleAssignedSitesModel
{
    public int SiteId { get; set; }

    public bool Checked { get; set; }

    public int Status { get; set; }

    public int PlanningSiteId { get; set; }
}