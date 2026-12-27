namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

/// <summary>The localization keys (Resources/localization.json) of the Medarbejdere view's refusals and notes.</summary>
public static class ComplianceWorkerErrors
{
    public const string FirstNameRequired = "ComplianceWorkerFirstNameRequired";
    public const string LastNameRequired = "ComplianceWorkerLastNameRequired";
    public const string PhoneRequired = "ComplianceWorkerPhoneRequired";
    public const string HireDateRequired = "ComplianceWorkerHireDateRequired";
    public const string PropertyRequired = "ComplianceWorkerPropertyRequired";
    public const string PropertyNotFound = "ComplianceWorkerPropertyNotFound";
    public const string ReferencePeriodInvalid = "ComplianceWorkerReferencePeriodInvalid";
    public const string RoleNotFound = "ComplianceWorkerRoleNotFound";
    public const string EmployeeNoInUse = "ComplianceWorkerEmployeeNoInUse";
    public const string ResignDateRequired = "ComplianceWorkerResignDateRequired";
    public const string ResignReasonInvalid = "ComplianceWorkerResignReasonInvalid";
    public const string ResignReasonTextInvalid = "ComplianceWorkerResignReasonTextInvalid";
    public const string NotFound = "ComplianceWorkerNotFound";
    public const string InitialsExhausted = "ComplianceWorkerInitialsExhausted";
    public const string PhotoInvalid = "ComplianceWorkerPhotoInvalid";
    public const string PhotoNotFound = "ComplianceWorkerPhotoNotFound";

    /// <summary>R10: a takeover names a successor who is not an active worker, or the leaving worker.</summary>
    public const string TakeoverInvalid = "ComplianceWorkerTakeoverInvalid";

    /// <summary>R10: another Ophør or Redigér is being saved; try again.</summary>
    public const string Busy = "ComplianceWorkerBusy";

    /// <summary>R13: a bulk "Tildel" with no property or group chosen.</summary>
    public const string BulkNothingChosen = "ComplianceWorkerBulkNothingChosen";

    /// <summary>R13: a bulk mode the call does not have.</summary>
    public const string BulkModeInvalid = "ComplianceWorkerBulkModeInvalid";

    /// <summary>R13: a chosen group is not a live group.</summary>
    public const string BulkGroupNotFound = "ComplianceWorkerBulkGroupNotFound";

    /// <summary>R13: the chosen language is not an active language.</summary>
    public const string BulkLanguageInvalid = "ComplianceWorkerBulkLanguageInvalid";

    /// <summary>R12: Adhoc or Kemi on for a worker with no property.</summary>
    public const string FunctionsNoProperty = "ComplianceWorkerFunctionsNoProperty";

    /// <summary>R12: Adhoc off for a worker with open Adhoc tasks (the old dialog's HasWorkOrdersAssigned rule).</summary>
    public const string FunctionsAdhocOpenTasks = "ComplianceWorkerFunctionsAdhocOpenTasks";

    /// <summary>R12: Arkiv on for a worker without a login e-mail.</summary>
    public const string FunctionsArchiveNeedsLogin = "ComplianceWorkerFunctionsArchiveNeedsLogin";

    /// <summary>R12: Kemi off for a Kemi administrator; changed under Kemi.</summary>
    public const string FunctionsChemicalAdmin = "ComplianceWorkerFunctionsChemicalAdmin";

    /// <summary>R12: Kemi off for a worker with Remove, Stock or ManageLocations; changed under Kemi.</summary>
    public const string FunctionsChemicalRights = "ComplianceWorkerFunctionsChemicalRights";

    /// <summary>R12: the shared save answered, but the cell did not end at its target.</summary>
    public const string FunctionsNotApplied = "ComplianceWorkerFunctionsNotApplied";

    /// <summary>R12: an empty draft.</summary>
    public const string FunctionsNothingChanged = "ComplianceWorkerFunctionsNothingChanged";

    /// <summary>R12: a cell that is not Adhoc, Arkiv or Kemi (the others are read only).</summary>
    public const string FunctionsNotWritable = "ComplianceWorkerFunctionsNotWritable";

    /// <summary>R12: more changes than one apply takes.</summary>
    public const string FunctionsTooManyChanges = "ComplianceWorkerFunctionsTooManyChanges";

    /// <summary>R12: the same cell twice.</summary>
    public const string FunctionsDuplicateCell = "ComplianceWorkerFunctionsDuplicateCell";

    /// <summary>A note, not a refusal: Redigér of a worker who has no "Ansættelsesdato".</summary>
    public const string HireDateMissing = "ComplianceWorkerHireDateMissing";

    /// <summary>A note, not a refusal: the worker is in no group, so group-assigned events do not reach them.</summary>
    public const string NoGroup = "ComplianceWorkerNoGroup";
}
