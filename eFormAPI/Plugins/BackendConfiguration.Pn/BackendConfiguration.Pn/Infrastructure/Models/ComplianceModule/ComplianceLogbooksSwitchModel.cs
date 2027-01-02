namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceModule;

/// <summary>The body of PUT compliance-module/logbooks-switch: the wanted state of the "Logbøger" switch.</summary>
public sealed class ComplianceLogbooksSwitchModel
{
    public bool Enabled { get; set; }
}
