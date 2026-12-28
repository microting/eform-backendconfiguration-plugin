#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;

/// <summary>One set in "Program"'s list.</summary>
public sealed class ControlSetListItemModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsLocked { get; set; }

    /// <summary>The live templates of the set.</summary>
    public int TemplateCount { get; set; }

    /// <summary>
    /// True when the set has a rollout and the set, or one of its templates, changed after the latest run of its
    /// rollouts started: "Sættet er opdateret, kør udrulningen igen".
    /// </summary>
    public bool UpdatedSinceLastRun { get; set; }

    /// <summary><see cref="ControlSetKinds.Miljoetilsyn"/> for Microting's locked set, else <see cref="ControlSetKinds.Own"/>.</summary>
    public string Kind { get; set; } = ControlSetKinds.Own;

    /// <summary>The set's newest live rollout ("its run"), or null before the first "Start".</summary>
    public int? RolloutId { get; set; }

    /// <summary>"Kørt N gange": the highest run number of that rollout; 0 when it has not run.</summary>
    public int RunCount { get; set; }

    /// <summary>"Senest gemt": when that rollout's latest run started (UTC); null when it has not run.</summary>
    public System.DateTime? LastRunAt { get; set; }

    /// <summary>"· M ejendomme": the live properties of that rollout.</summary>
    public int PropertyCount { get; set; }

    /// <summary>"Opretter": the Danish names of the set's first four templates, in order.</summary>
    public List<string> TaskNames { get; set; } = new();
}

/// <summary>The values of <see cref="ControlSetListItemModel.Kind"/>.</summary>
public static class ControlSetKinds
{
    public const string Miljoetilsyn = "miljoetilsyn";
    public const string Own = "own";
}

/// <summary>A set with its templates in order.</summary>
public sealed class ControlSetModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsLocked { get; set; }
    public List<ControlSetTemplateModel> Templates { get; set; } = new();
}

/// <summary>
/// The name and description of a new or renamed set. "Ny kontrol" and "Redigér kontrol" also send
/// <see cref="Templates"/>, saved with the name in one transaction; null leaves the set's templates as they are.
/// </summary>
public sealed class ControlSetCreateModel
{
    public string? Name { get; set; }
    public string? Description { get; set; }

    /// <summary>The set's templates, in order, as <c>PUT sets/{id}/templates</c> takes them; when sent, at least one.</summary>
    public List<ControlSetTemplateModel>? Templates { get; set; }
}

/// <summary>
/// One template of a set. On save only <see cref="ControlTemplateId"/>, <see cref="AppliesTo"/> and the fallback
/// are read; the order is the order of the list. The rest is given by the server.
/// </summary>
public sealed class ControlSetTemplateModel
{
    public int ControlTemplateId { get; set; }

    /// <summary>The template's Danish name.</summary>
    public string TemplateName { get; set; } = string.Empty;

    public int SortOrder { get; set; }
    public ControlAppliesTo AppliesTo { get; set; }

    /// <summary>The rhythm of a template whose fields are all "Altid" (RepeatType: Week 2, Month 3, Year 4).</summary>
    public int? FallbackRepeatType { get; set; }

    public int? FallbackRepeatEvery { get; set; }

    /// <summary>The control's rhythm in Danish, e.g. "Hver måned (Vandmåler aflæst)", or "Ingen felter vises".</summary>
    public string RhythmText { get; set; } = string.Empty;

    /// <summary>The template's fields, as the template list counts them.</summary>
    public int FieldCount { get; set; }
}
