// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

public class AreaRuleNameAndTypeSpecificFields
{
    public string TranslatedName { get; set; }

    public TypeSpecificField TypeSpecificFields { get; set; }
}
