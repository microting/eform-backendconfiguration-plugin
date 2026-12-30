// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

public class TaskWorkerModel
{
    /// <summary>
    /// id area rule planning (translated)
    /// </summary>
    public int Id { get; set; }

    public string PropertyName { get; set; }

    public int PropertyId { get; set; }

    /// <summary>
    /// name area - name area rule (all translated)
    /// </summary>
    public string Path { get; set; }

    /// <summary>
    /// name item planning (translated)
    /// </summary>
    public string ItemName { get; set; }

    public AreaRuleNameAndTypeSpecificFields AreaRule{ get; set; }
}