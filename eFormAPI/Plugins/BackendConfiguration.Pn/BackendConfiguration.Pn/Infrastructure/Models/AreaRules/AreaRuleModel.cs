// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Infrastructure.Models.PropertyAreas;

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

using System.Collections.Generic;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

public class AreaRuleModel
{
    public int Id { get; set; }

    public int? EformId { get; set; }

    public string EformName { get; set; }

    public bool IsDefault { get; set; }

    public List<CommonDictionaryModel> TranslatedNames { get; set; }
        = [];

    // AreaRuleT1Model | AreaRuleT2Model | AreaRuleT3Model | AreaRuleT5Model
    public TypeSpecificFields TypeSpecificFields { get; set; }

    public AreaRulePlanningModel Planning { get; set; }

    public int SecondaryeFormId { get; set; }

    public string SecondaryeFormName { get; set; }
}