#nullable enable
using System;
using System.Linq.Expressions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

/// <summary>
/// Which control rule hits are still owed a follow-up: what the office registration's repeat makes (and, part 4b, the
/// retry of an app round), and what the Status tab reports as <c>FollowUpsPending</c> ("Opret opfølgninger igen").
/// </summary>
internal static class ControlFollowUpRules
{
    /// <summary>A live office hit whose follow-up is not made yet.</summary>
    internal static readonly Expression<Func<ControlRuleHit, bool>> Owed = x =>
        x.WorkflowState != Constants.WorkflowStates.Removed && x.AdhocTaskId == null
        && x.Source == ControlHitSource.Office && x.Action == FieldRuleAction.CreateFollowUp;

    /// <summary><see cref="Owed"/> for hits already read.</summary>
    internal static readonly Func<ControlRuleHit, bool> IsOwed = Owed.Compile();

    /// <summary>
    /// Part 4b: a live follow-up rule hit of the worker's completion in the app. A round that has one was completed in
    /// the app too (the office's reply raced it), and that rule makes the follow-up: the office makes none of its own.
    /// An app round whose rules only asked for a photo or a comment, or sent a reminder, made no follow-up, so the
    /// office still makes its own.
    /// </summary>
    internal static readonly Expression<Func<ControlRuleHit, bool>> AppRuled = x =>
        x.WorkflowState != Constants.WorkflowStates.Removed && x.Source == ControlHitSource.App && x.FieldRuleId > 0
        && x.Action == FieldRuleAction.CreateFollowUp;

    /// <summary><see cref="AppRuled"/> for hits already read.</summary>
    internal static readonly Func<ControlRuleHit, bool> IsAppRuled = AppRuled.Compile();

    /// <summary>
    /// Part 4b (final review I2): an <see cref="AppRuled"/> hit whose follow-up is not made yet. An app completion is
    /// never sent again once it succeeded, so the Status tab's retry ("Opret opfølgninger igen") is what finishes it,
    /// on a round that is done. A reminder hit is never owed: one recorded while the reminder gate is off waits by
    /// design (I7).
    /// </summary>
    internal static readonly Expression<Func<ControlRuleHit, bool>> AppOwed = x =>
        x.WorkflowState != Constants.WorkflowStates.Removed && x.AdhocTaskId == null && x.Source == ControlHitSource.App
        && x.FieldRuleId > 0 && x.Action == FieldRuleAction.CreateFollowUp;

    /// <summary><see cref="AppOwed"/> for hits already read.</summary>
    internal static readonly Func<ControlRuleHit, bool> IsAppOwed = AppOwed.Compile();
}
