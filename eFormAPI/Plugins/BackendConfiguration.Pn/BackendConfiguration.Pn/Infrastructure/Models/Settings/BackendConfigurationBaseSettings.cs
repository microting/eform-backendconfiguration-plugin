namespace BackendConfiguration.Pn.Infrastructure.Models.Settings;

public class BackendConfigurationBaseSettings
{
    public int MaxChrNumbers { get; set; }
    public int MaxCvrNumbers { get; set; }

    /// <summary>Minimum Compliance app version (major.minor.patch) on Android; empty = no minimum.</summary>
    public string MinAppVersionAndroid { get; set; } = "";

    /// <summary>Minimum Compliance app version (major.minor.patch) on iOS; empty = no minimum.</summary>
    public string MinAppVersionIos { get; set; } = "";
}