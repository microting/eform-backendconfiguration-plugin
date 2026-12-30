// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

using System;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

public class AreaRuleTypePlanningModel
{
    public int? RepeatEvery { get; set; }

    public int? RepeatType { get; set; }

    public AreaRuleT2TypesEnum Type { get; set; }

    public AreaRuleT2AlarmsEnum Alarm { get; set; }

    public DateTime? EndDate { get; set; }

    public int DayOfWeek { get; set; }

    public int DayOfMonth { get; set; }

    //public bool? ChecklistStable { get; set; }

    //public bool? TailBite { get; set; }

    public bool HoursAndEnergyEnabled { get; set; }
}