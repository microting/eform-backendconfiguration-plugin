// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

using System.Collections.Generic;

public class AreaRulesCreateModel
{
    public int PropertyAreaId { get; set; }

    public List<AreaRuleCreateModel> AreaRules { get; set; }
        = [];
}