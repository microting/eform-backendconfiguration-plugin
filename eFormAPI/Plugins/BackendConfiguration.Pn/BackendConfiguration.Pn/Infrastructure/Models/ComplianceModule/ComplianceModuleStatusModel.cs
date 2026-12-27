namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceModule;

/// <summary>Whether the compliance module is on for this tenant (GET/PUT compliance-module/status).</summary>
public sealed class ComplianceModuleStatusModel
{
    public bool Enabled { get; set; }

    /// <summary>Read only: the module and the logbook switch (LogbooksSwitch) are both on. Ignored on PUT.</summary>
    public bool LogbooksEnabled { get; set; }
}
