#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;

/// <summary>"Egenkontrol › Program › Miljøtilsyn": the property list (E3).</summary>
public sealed class MiljoetilsynPropertyListModel
{
    /// <summary>False until the locked Miljøtilsyn set is published on the tenant; the page then says so.</summary>
    public bool SetPublished { get; set; }

    public List<MiljoetilsynPropertyRow> Items { get; set; } = new();
}

/// <summary>One property of the list, with the counts of its Miljøtilsyn setup.</summary>
public sealed class MiljoetilsynPropertyRow
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Address { get; set; }
    public string? ZipCode { get; set; }
    public string? City { get; set; }
    public string? Chr { get; set; }
    public string? Cvr { get; set; }
    public string? OwnerName { get; set; }

    /// <summary>Live elements of the Kontrolplan group on the property itself.</summary>
    public int ControlPlanCount { get; set; }

    /// <summary>Live elements of the Miljøteknologi group on the property itself.</summary>
    public int TechnologyCount { get; set; }

    /// <summary>Open Miljøtilsyn tanks (old "03. Flydelag" tanks are not counted).</summary>
    public int TankCount { get; set; }

    /// <summary>Stall sections with a live element (step 2, E4).</summary>
    public int StallSectionCount { get; set; }

    /// <summary>"Opsat": the property is in the Miljøtilsyn setup (its rollout).</summary>
    public bool IsSetUp { get; set; }
}

/// <summary>Step 1 for the chosen properties: the element groups of the set, and each property's choices and tanks.</summary>
public sealed class MiljoetilsynSetupModel
{
    public List<MiljoetilsynElementGroup> Groups { get; set; } = new();
    public List<MiljoetilsynPropertySetup> Properties { get; set; } = new();
}

/// <summary>A group of elements (Kontrolplan, Miljøteknologi): the set rows whose template is in that locked folder.</summary>
public sealed class MiljoetilsynElementGroup
{
    public string Name { get; set; } = string.Empty;
    public List<MiljoetilsynElement> Elements { get; set; } = new();
}

/// <summary>One element: a set row of the locked set, named by its template's Danish name.</summary>
public sealed class MiljoetilsynElement
{
    public int SetTemplateId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The retired general Fodersystem: shown only where a property already has it ticked.</summary>
    public bool Retired { get; set; }
}

public sealed class MiljoetilsynPropertySetup
{
    public int PropertyId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The set rows switched on for the property itself.</summary>
    public List<int> ElementIds { get; set; } = new();

    /// <summary>The Miljøtilsyn tanks, open ones first, then the closed ones (Genopret).</summary>
    public List<MiljoetilsynTank> Tanks { get; set; } = new();

    /// <summary>The old "03. Flydelag" tanks with a running task: read only, "Kører i den gamle opsætning".</summary>
    public List<MiljoetilsynOldTank> OldTanks { get; set; } = new();
}

public sealed class MiljoetilsynTank
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsOpen { get; set; }
    public bool HasAlarm { get; set; }

    /// <summary>When the tank was closed (Nedlæg); null while it is open.</summary>
    public DateTime? ClosedAt { get; set; }

    public string? ClosedReason { get; set; }

    /// <summary>The tank has had a control: its type is changed only through "Skift type" (E4).</summary>
    public bool HasHadControl { get; set; }
}

public sealed class MiljoetilsynOldTank
{
    public string Name { get; set; } = string.Empty;
    public bool? IsOpen { get; set; }
    public bool? HasAlarm { get; set; }
}

/// <summary>"Næste" in step 1: the choices of each shown property and the edits to its open tanks.</summary>
public sealed class MiljoetilsynSetupSaveModel
{
    public List<MiljoetilsynPropertySave> Properties { get; set; } = new();
}

public sealed class MiljoetilsynPropertySave
{
    public int PropertyId { get; set; }
    public List<int> ElementIds { get; set; } = new();
    public List<MiljoetilsynTankSave> Tanks { get; set; } = new();
}

public sealed class MiljoetilsynTankSave
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsOpen { get; set; }
    public bool HasAlarm { get; set; }
}

/// <summary>"Tilføj beholder".</summary>
public sealed class MiljoetilsynTankCreateModel
{
    public string Name { get; set; } = string.Empty;
    public bool IsOpen { get; set; } = true;
    public bool HasAlarm { get; set; }
}

/// <summary>"Nedlæg": the reason is optional.</summary>
public sealed class MiljoetilsynTankCloseModel
{
    public string? Reason { get; set; }
}
