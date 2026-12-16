namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

/// <summary>
/// GetCreatePolicy (spec §9.2, decision K6): whether the caller's create on a property becomes a submission
/// ("Til fordeling") under "Medarbejdere sender kun opgaver ind".
/// </summary>
public class AdhocCreatePolicyModel
{
    public bool Locked { get; set; }

    public bool IsLeader { get; set; }

    /// <summary>The rule key that locks (<c>submit_only</c>), or "" when unlocked.</summary>
    public string Reason { get; set; } = "";
}
