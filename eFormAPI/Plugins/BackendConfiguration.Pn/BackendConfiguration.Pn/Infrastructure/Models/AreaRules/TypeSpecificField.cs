// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.AreaRules;

using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

public class TypeSpecificField
{
    public int? EformId { get; set; }

    public AreaRuleT2TypesEnum? Type { get; set; }

    public AreaRuleT2AlarmsEnum? Alarm { get; set; }

    public int? DayOfWeek { get; set; }

    public int? RepeatEvery { get; set; }

    public int? RepeatType { get; set; }

    public bool? ComplianceEnabled { get; set; }

    public bool? ComplianceModifiable { get; set; }

    public bool? Notifications { get; set; }

    public bool? NotificationsModifiable { get; set; }
}