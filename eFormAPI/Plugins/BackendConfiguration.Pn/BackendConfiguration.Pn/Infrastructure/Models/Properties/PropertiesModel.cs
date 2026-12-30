// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
using JetBrains.Annotations;

namespace BackendConfiguration.Pn.Infrastructure.Models.Properties;

using System.Collections.Generic;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

public class PropertiesModel
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public string Chr { get; set; } = null!;

    public string Address { get; set; } = null!;

    public List<CommonDictionaryModel> Languages { get; set; } = [];

    public bool IsWorkersAssigned { get; set; }

    public string Cvr { get; set; } = null!;

    public int ComplianceStatus { get; set; }

    public int ComplianceStatusThirty { get; set; }

    public bool WorkorderEnable { get; set; }

    /// <summary>Tail biting (Halebid) is switched on: its TailBiteProperty row is Enabled.</summary>
    public bool TailBiteEnabled { get; set; }

    public int? WorkorderEntityListId { get; set; }

    public string? IndustryCode { get; set; }

    public bool IsFarm { get; set; }

    public string MainMailAddress { get; set; } = null!;
}