// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
using JetBrains.Annotations;

namespace BackendConfiguration.Pn.Infrastructure.Models.Properties;

using System.Collections.Generic;

public class PropertyCreateModel
{
    public string Name { get; set; } = null!;

    public string Chr { get; set; } = null!;

    public string Address { get; set; } = null!;

    public List<int> LanguagesIds { get; set; } = [];

    public string Cvr { get; set; } = null!;

    public bool WorkorderEnable { get; set; }

    /// <summary>Switch tail biting (Halebid) on once the property exists.</summary>
    public bool TailBiteEnabled { get; set; }

    public string? IndustryCode { get; set; }

    public bool IsFarm { get; set; }

    public string MainMailAddress { get; set; } = null!;

    public string FullName()
    {
        return string.IsNullOrEmpty(Address) ? Name : $"{Name} - {Address}";
    }
}