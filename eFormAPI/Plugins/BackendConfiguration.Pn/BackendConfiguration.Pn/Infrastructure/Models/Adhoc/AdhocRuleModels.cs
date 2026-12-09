#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System.Collections.Generic;

/// <summary>GET rules (spec §9.4, §17.1): one Adhoc rule as the Regler tab shows it.</summary>
public class AdhocRuleModel
{
    public string Key { get; set; } = "submit_only";
    public bool Enabled { get; set; }

    /// <summary>The rule applies to every employee; exclusive with <see cref="GroupIds"/> (W33).</summary>
    public bool AppliesToAll { get; set; }

    /// <summary>SDK Tags.Id of the worker groups the rule applies to.</summary>
    public List<int> GroupIds { get; set; } = [];

    /// <summary>
    /// Distinct flutter-adhoc installs reported in the last 30 days below AdhocMinClientVersion (or below
    /// AdhocFirstUpgradedClientVersion while that is unset): the Regler tab warns before the rule is switched on.
    /// </summary>
    public int OldClientInstalls30d { get; set; }
}

/// <summary>PUT rules/submit_only: the new state. Groups given clear AppliesToAll; AppliesToAll clears the groups.</summary>
public class AdhocRuleUpdateModel
{
    public bool Enabled { get; set; }
    public bool AppliesToAll { get; set; }
    public List<int> GroupIds { get; set; } = [];
}
