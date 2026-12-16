namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

/// <summary>Adhoc roles (spec §6.2), ordered: a higher value includes everything a lower one may do.</summary>
public enum AdhocRole
{
    None = 0,
    Employee = 1,
    Leader = 2,
    WebAdhoc = 3,
    Owner = 4
}
