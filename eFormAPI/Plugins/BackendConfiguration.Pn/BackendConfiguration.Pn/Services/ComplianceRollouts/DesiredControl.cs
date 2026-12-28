#nullable enable
using System;
using System.Collections.Generic;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// One control a rollout wants on a property: its key (property, template, place, part), the form, the names in every
/// active language, the rhythm (null with <see cref="SkipReason"/> when skipped) and the group.
/// </summary>
/// <param name="LocationKey">The place's id, or 0 for the whole property.</param>
/// <param name="OwnPointsDanishName">
/// The Danish name the control's own points (Task 11) should carry, "&lt;template&gt; – &lt;place&gt; – egne punkter";
/// null where no builder worked it out (the own points then keep the name they have).
/// </param>
/// <param name="PlannedStartDate">
/// The task's planned start date from the rollout's plan per task (E2); null for a rollout saved without one, whose
/// tasks start on its DefaultStartDate and are not compared on it.
/// </param>
public sealed record DesiredControl(int PropertyId, int ControlTemplateId, int? PropertyLocationId, int LocationKey,
    ControlTaskPart Part, int CheckListId, IReadOnlyList<CommonTranslationsModel> Names, string DanishName,
    ControlRhythm? Rhythm, string? SkipReason, int WorkerTagId, string? OwnPointsDanishName = null,
    DateTime? PlannedStartDate = null);
