namespace BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;

/// <summary>
/// Localization keys of "Udfør fra kontoret" (p4s4): the refusals, the field errors (shown after the field's label)
/// and the warning of a follow-up that could not be made.
/// </summary>
internal static class ComplianceOfficeRegistrationErrors
{
    public const string RoundNotFound = "ComplianceOfficeRoundNotFound";
    public const string AlreadyDone = "ComplianceOfficeAlreadyDone";
    public const string NotDeployed = "ComplianceOfficeNotDeployed";
    public const string DoneDateInFuture = "ComplianceOfficeDoneDateInFuture";

    /// <summary>The done date is not a date only (a time of day, or an offset the reading moved it by) (400).</summary>
    public const string DoneDateInvalid = "ComplianceOfficeDoneDateInvalid";
    public const string WorkerNotOnProperty = "ComplianceOfficeWorkerNotOnProperty";

    /// <summary>The compliance pages' own refusal of a round dated after today.</summary>
    public const string FutureTask = "FutureTaskCannotBeCompleted";

    public const string FieldRequired = "ComplianceOfficeFieldRequired";
    public const string FieldNotNumber = "ComplianceOfficeFieldNotNumber";
    public const string FieldUnknownOption = "ComplianceOfficeFieldUnknownOption";
    public const string FieldInvalidValue = "ComplianceOfficeFieldInvalidValue";
    public const string UnknownField = "ComplianceOfficeUnknownField";
    public const string DeviationNoteRequired = "ComplianceOfficeDeviationNoteRequired";
    public const string NoteTooLong = "ComplianceOfficeNoteTooLong";

    /// <summary>Another registration of the round holds its lock: try again (409).</summary>
    public const string Busy = "ComplianceOfficeBusy";

    public const string FollowUpFailed = "ComplianceOfficeFollowUpFailed";

    /// <summary>The round was registered, but the registrar and the deviations could not be stored (a warning).</summary>
    public const string RecordFailed = "ComplianceOfficeRecordFailed";
}
