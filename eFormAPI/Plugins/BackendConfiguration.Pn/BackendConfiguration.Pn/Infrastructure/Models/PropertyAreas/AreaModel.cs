// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.PropertyAreas;

using System.Collections.Generic;
using Microting.eForm.Dto;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

public class AreaModel
{
    public int Id { get; set; }

    public string Name { get; set; }

    public AreaTypesEnum Type { get; set; }

    public List<CommonDictionaryModel> Languages { get; set; }
        = [];

    public List<SiteDto> AvailableWorkers { get; set; }
        = [];

    public AreaInitialFields InitialFields { get; set; }

    public string InfoBox { get; set; }

    public string Placeholder { get; set; }

    public string NewItemName { get; set; }

    public int GroupId { get; set; }
}