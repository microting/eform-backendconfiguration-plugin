// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Properties;

using System.Collections.Generic;

public class PropertiesUpdateModel
{
    public int Id { get; set; }

    public string Name { get; set; }

    public string Chr { get; set; }

    public string Address { get; set; }

    public string Cvr { get; set; }

    public List<int> LanguagesIds { get; set; }

    public bool WorkorderEnable { get; set; }

    /// <summary>Tail biting (Halebid) on or off; null leaves it as it is (a client that does not send it changes nothing).</summary>
    public bool? TailBiteEnabled { get; set; }

    public string MainMailAddress { get; set; }

    public string FullName()
    {
        return $"0. {Name} - {Address}";
    }
}