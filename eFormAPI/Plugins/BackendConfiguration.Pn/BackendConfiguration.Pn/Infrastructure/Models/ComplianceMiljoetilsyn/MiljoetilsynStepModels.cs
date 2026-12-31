#nullable enable
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;

// ------------------------------------------------------------------ step 2, Staldafsnit (E4)

/// <summary>Step 2 for the chosen properties: their stall sections and which of them get the per-section task.</summary>
public sealed class MiljoetilsynSectionsModel
{
    /// <summary>The set's per-section tasks (Gylleudslusning); empty while the set has none.</summary>
    public List<MiljoetilsynElement> SectionElements { get; set; } = [];

    /// <summary>The chosen properties with a per-section task ticked in step 1.</summary>
    public List<MiljoetilsynPropertySections> Properties { get; set; } = [];

    /// <summary>The names of the chosen properties without one: they are not part of step 2.</summary>
    public List<string> Without { get; set; } = [];
}

public sealed class MiljoetilsynPropertySections
{
    public int PropertyId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The open stables a new section can be placed in ("Stald"): those not inside another stable.</summary>
    public List<MiljoetilsynStable> Stables { get; set; } = [];

    /// <summary>The open stables with no open stable inside them, each a stall section.</summary>
    public List<MiljoetilsynSection> Sections { get; set; } = [];
}

public sealed class MiljoetilsynStable
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class MiljoetilsynSection
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The stable the section is in; null at the top.</summary>
    public string? StableName { get; set; }

    /// <summary>The per-section task is on for this section.</summary>
    public bool IsOn { get; set; }

    /// <summary>A control has been made here: × closes the section (history kept) instead of deleting it.</summary>
    public bool HasHadControl { get; set; }
}

/// <summary>"Opret flere": Antal sections named "‹Navn› N", N going on from the highest already taken.</summary>
public sealed class MiljoetilsynSectionsCreateModel
{
    public int Count { get; set; }
    public string? Name { get; set; }

    /// <summary>
    /// Skallen's "Navn / Fra / Til": the exact names to make (the client builds "Klima 1" … "Klima 10", or just the name).
    /// When given, <see cref="Count"/> is ignored and a name the property already has below the stable is skipped.
    /// </summary>
    public List<string>? Names { get; set; }

    /// <summary>The stable to make them in; null makes them at the top.</summary>
    public int? StableId { get; set; }

    /// <summary>"Gylleudslusning: Ja": the new sections get the per-section task at once.</summary>
    public bool IsOn { get; set; }
}

/// <summary>"Næste: Tjeklister": the sections that get the per-section task, per property.</summary>
public sealed class MiljoetilsynSectionsSaveModel
{
    public List<MiljoetilsynPropertySectionsSave>? Properties { get; set; }
}

public sealed class MiljoetilsynPropertySectionsSave
{
    public int PropertyId { get; set; }
    public List<int>? SectionIds { get; set; }
}

// ------------------------------------------------------------------ step 3, Tjeklister (E4)

/// <summary>Step 3: a checklist per task for all chosen properties, and where one property differs.</summary>
public sealed class MiljoetilsynTemplatesModel
{
    /// <summary>Every live scheduled checklist a task can use, by Danish name.</summary>
    public List<MiljoetilsynTemplateOption> Options { get; set; } = [];

    /// <summary>The tasks on for at least one chosen property, in set order.</summary>
    public List<MiljoetilsynTaskTemplate> Tasks { get; set; } = [];

    public List<MiljoetilsynPropertyTemplates> Properties { get; set; } = [];
}

public sealed class MiljoetilsynTemplateOption
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The checklist's folder path ("Miljøtilsyn › Kontrolplan"); null when it has none.</summary>
    public string? Folder { get; set; }

    /// <summary>The Danish labels of the checklist's points, in order ("5 punkter: …").</summary>
    public List<string> Points { get; set; } = [];
}

public sealed class MiljoetilsynTaskTemplate
{
    public int SetTemplateId { get; set; }

    /// <summary>The element's name (Fodersystem, Gylleudslusning, …).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The area the element sits in (Kontrolplan, Miljøteknologi, …), as step 1 groups it.</summary>
    public string Group { get; set; } = string.Empty;

    /// <summary>The element sits in Miljøteknologi (its task reads "Drift af ...").</summary>
    public bool IsTechnology { get; set; }

    /// <summary>The set row's own checklist: "Standard" when nothing else is chosen.</summary>
    public int OwnTemplateId { get; set; }

    /// <summary>One control per ticked stall section (Gylleudslusning).</summary>
    public bool PerSection { get; set; }

    /// <summary>The checklist chosen for all; null is the set row's own.</summary>
    public int? ControlTemplateId { get; set; }

    /// <summary>"Ingen skabelon": no control is made for this task.</summary>
    public bool NoTemplate { get; set; }
}

public sealed class MiljoetilsynPropertyTemplates
{
    public int PropertyId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The property's tasks with what it uses; ControlTemplateId null and NoTemplate false is "Standard".</summary>
    public List<MiljoetilsynTemplateChoice> Choices { get; set; } = [];

    /// <summary>The sections with the per-section task on.</summary>
    public int SectionCount { get; set; }

    /// <summary>The open tanks, each with the checklist its type fixes.</summary>
    public List<MiljoetilsynTankTemplate> Tanks { get; set; } = [];
}

public sealed class MiljoetilsynTemplateChoice
{
    public int SetTemplateId { get; set; }
    public int? ControlTemplateId { get; set; }
    public bool NoTemplate { get; set; }
}

public sealed class MiljoetilsynTankTemplate
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsOpen { get; set; }
    public bool HasAlarm { get; set; }

    /// <summary>The checklist of the tank's type; null when the set has none for it (no control is made).</summary>
    public string? TemplateName { get; set; }
}

/// <summary>"Gemmes som Miljøtilsyn": the choices for all and per property; answers the Miljøtilsyn setup's id.</summary>
public sealed class MiljoetilsynTemplatesSaveModel
{
    public List<int>? PropertyIds { get; set; }
    public List<MiljoetilsynTemplateChoice>? ForAll { get; set; }
    public List<MiljoetilsynPropertyChoicesSave>? Properties { get; set; }
}

public sealed class MiljoetilsynPropertyChoicesSave
{
    public int PropertyId { get; set; }
    public List<MiljoetilsynTemplateChoice>? Choices { get; set; }
}
