#nullable enable
using System;
using System.Linq.Expressions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

/// <summary>
/// Which control rule hits are still owed a follow-up: what the office registration's repeat makes, and what the
/// Status tab reports as <c>FollowUpsPending</c> ("Opret opfølgninger igen").
/// </summary>
internal static class ControlFollowUpRules
{
    /// <summary>A live office hit whose follow-up is not made yet.</summary>
    internal static readonly Expression<Func<ControlRuleHit, bool>> Owed = x =>
        x.WorkflowState != Constants.WorkflowStates.Removed && x.AdhocTaskId == null
        && x.Source == ControlHitSource.Office && x.Action == FieldRuleAction.CreateFollowUp;

    /// <summary><see cref="Owed"/> for hits already read.</summary>
    internal static readonly Func<ControlRuleHit, bool> IsOwed = Owed.Compile();
}
