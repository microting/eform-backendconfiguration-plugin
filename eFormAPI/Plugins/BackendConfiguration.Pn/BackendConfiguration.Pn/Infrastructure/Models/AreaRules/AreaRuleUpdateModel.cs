// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

using System.Collections.Generic;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using PropertyAreas;

public class AreaRuleUpdateModel
{
    public int Id { get; set; }

    public string EformName { get; set; }

    public int EformId{ get; set; }

    public List<string> Languages { get; set; }
        = [];

    public List<CommonTranslationsModel> TranslatedNames { get; set; }
        = [];

    // AreaRuleT1Model | AreaRuleT2Model | AreaRuleT3Model | AreaRuleT5Model
    public TypeSpecificFields TypeSpecificFields { get; set; }
}