// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Infrastructure.Models.Pools;

namespace BackendConfiguration.Pn.Infrastructure.Models.PropertyAreas;

using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

public class TypeSpecificFields
{
    public int? EformId { get; set; }

    public AreaRuleT2TypesEnum? Type { get; set; }

    public AreaRuleT2AlarmsEnum? Alarm { get; set; }

    public int? DayOfWeek { get; set; }

    public bool HoursAndEnergyEnabled { get; set; }

    public int? RepeatEvery { get; set; }

    public PoolHoursModel PoolHoursModel { get; set; }
}