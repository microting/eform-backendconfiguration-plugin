namespace BackendConfiguration.Pn.Infrastructure.Models.Settings;

public class AppVersionPolicyModel
{
    public string MinAppVersionAndroid { get; set; } = "";
    public string MinAppVersionIos { get; set; } = "";

    /// <summary>Set on GET only: true for the tenant's first user, who alone may PUT.</summary>
    public bool CanEdit { get; set; }
}
