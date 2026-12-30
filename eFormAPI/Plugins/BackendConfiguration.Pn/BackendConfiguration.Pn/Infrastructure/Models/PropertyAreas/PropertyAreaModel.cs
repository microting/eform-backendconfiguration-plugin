// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.PropertyAreas;

using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

public class PropertyAreaModel
{
    public int? Id { get; set; }

    public string Name { get; set; }

    public string Description { get; set; }

    public bool Activated { get; set; }

    public bool Status { get; set; }

    public int AreaId { get; set; }

    public AreaTypesEnum Type { get; set; }
}