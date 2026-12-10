namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

/// <summary>The rows of the §6.3 permission matrix, decided by <see cref="AdhocPolicy.Allows"/>.</summary>
public enum AdhocOperation
{
    See,
    Create,
    Edit,
    Dispatch,
    Reassign,
    Complete,
    Uncomplete,
    Comment,
    AddPhoto,
    RemovePhoto,
    Archive,
    Restore,
    Delete,
    ManageFolders,
    ReadRules,
    WriteRules,
    ManageLabels,
    MarkSeen,
    ReadKpis
}
