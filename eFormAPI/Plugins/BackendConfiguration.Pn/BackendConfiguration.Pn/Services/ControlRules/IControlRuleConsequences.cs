#nullable enable
using System.Threading;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>
/// What a done round's rule hits lead to: a follow-up for each CreateFollowUp hit, a reminder for each SendReminder
/// hit. The hit decides whether a consequence is owed; this makes the ones still missing.
/// </summary>
public interface IControlRuleConsequences
{
    /// <summary>
    /// Every pending consequence of the case's rule hits (FieldRuleId &gt; 0): a follow-up for each CreateFollowUp hit
    /// without AdhocTaskId, a reminder for each SendReminder hit without RemindOn (only while
    /// <see cref="ControlRemindersSwitch"/> is on). Never throws: a failure is logged (ids only) and leaves the hit
    /// pending for the next finish. Called with <see cref="CancellationToken.None"/>.
    /// </summary>
    Task FinishAsync(int caseId, CancellationToken ct = default);
}
