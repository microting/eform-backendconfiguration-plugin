#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;

/// <summary>"Udfør fra kontoret": what the dialog needs to register one round.</summary>
public sealed class OfficeRegistrationFormModel
{
    public int ComplianceId { get; set; }
    public int PropertyId { get; set; }
    public string PropertyName { get; set; } = "";
    public string ControlName { get; set; } = "";

    /// <summary>The round's deadline (the day it is planned for).</summary>
    public DateTime PlannedDate { get; set; }

    /// <summary>The worker who did this control most often, while still a worker on the property.</summary>
    public int? DefaultWorkerSiteId { get; set; }

    /// <summary>The property's live workers, by name.</summary>
    public List<OfficeRegistrationWorkerModel> Workers { get; set; } = [];

    /// <summary>The round's fields as the app shows them (left-out fields are not here).</summary>
    public List<OfficeRegistrationFieldModel> Fields { get; set; } = [];

    /// <summary>The office has already registered the round.</summary>
    public bool AlreadyRegistered { get; set; }
}

public sealed class OfficeRegistrationWorkerModel
{
    public int SiteId { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>One field of the round, in the user's language.</summary>
public sealed class OfficeRegistrationFieldModel
{
    public int FieldId { get; set; }
    public string Label { get; set; } = "";
    public string? Description { get; set; }
    public string FieldType { get; set; } = "";
    public bool Required { get; set; }

    /// <summary>False for a field the office cannot answer (a Picture: the photo is taken in the app).</summary>
    public bool OfficeCanFill { get; set; }

    public List<OfficeRegistrationOptionModel> Options { get; set; } = [];
    public string? Unit { get; set; }

    /// <summary>Invariant, as the template stores it ("2.5").</summary>
    public string? MinValue { get; set; }

    public string? MaxValue { get; set; }
    public int? Decimals { get; set; }
}

public sealed class OfficeRegistrationOptionModel
{
    public string Key { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>The body of the registration: who did the round, when, and the answers.</summary>
public sealed class OfficeRegistrationModel
{
    /// <summary>The worker ("Udført af"): a live site that works on the property.</summary>
    public int SiteId { get; set; }

    /// <summary>"Udført dato": not after today (Copenhagen). Only the date is read.</summary>
    public DateTime DoneDate { get; set; }

    /// <summary>Optional, at most 1000 characters; kept with the registration, not on the case.</summary>
    public string? Note { get; set; }

    public List<OfficeRegistrationAnswerModel> Answers { get; set; } = [];
}

public sealed class OfficeRegistrationAnswerModel
{
    public int FieldId { get; set; }
    public string? Value { get; set; }

    /// <summary>"Afvigelse": the field deviates; <see cref="DeviationNote"/> is then required.</summary>
    public bool Deviation { get; set; }

    public string? DeviationNote { get; set; }
}

public sealed class OfficeRegistrationResultModel
{
    public int CaseId { get; set; }

    /// <summary>The Adhoc follow-ups of the round's deviations.</summary>
    public List<int> FollowUpTaskIds { get; set; } = [];

    /// <summary>The round had been registered already; nothing was registered again.</summary>
    public bool AlreadyRegistered { get; set; }

    public List<string> Warnings { get; set; } = [];
}
