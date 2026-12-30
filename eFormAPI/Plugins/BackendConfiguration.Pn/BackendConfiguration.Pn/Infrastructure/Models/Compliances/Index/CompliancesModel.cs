// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.Compliances.Index;

using System;

public class CompliancesModel
{
    public int Id { get; set; }

    public string ControlArea { get; set; }

    public string ItemName { get; set; }

    public DateTime? Deadline { get; set; }

    /// <summary>
    /// The compliance's own stored <c>Deadline</c>, which the #1300 future-task guard judges.
    /// <see cref="Deadline"/> is the displayed date and is a day earlier for legacy rows (#1382).
    /// </summary>
    public DateTime ComplianceDeadline { get; set; }

    public List<KeyValuePair<int, string>> Responsible { get; set; }

    public int? ComplianceTypeId { get; set; }

    public int PlanningId { get; set; }

    public int EformId { get; set; }

    public int CaseId { get; set; }

    public DateTime CreatedAt { get; set; }
}