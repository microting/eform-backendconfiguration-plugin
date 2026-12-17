namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceModule;

/// <summary>Whether the compliance module is on for this tenant (GET/PUT compliance-module/status).</summary>
public sealed class ComplianceModuleStatusModel
{
    public bool Enabled { get; set; }
}
