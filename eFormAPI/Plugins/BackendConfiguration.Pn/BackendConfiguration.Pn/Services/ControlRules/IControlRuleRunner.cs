#nullable enable
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>
/// One rule run of a done round: its SDK case, its compliance and who completed it. <paramref name="OfficeNote"/>
/// is the comment evidence of a round done from the office (the registration's note); the app's is the case's
/// comment.
/// </summary>
public sealed record ControlRuleRun(int CaseId, int ComplianceId, ControlHitSource Source, string? OfficeNote = null);

/// <summary>
/// The answer rules of a control-template form, run on a done round's stored answers: one
/// <c>ControlRuleHits</c> row per fired rule.
/// </summary>
public interface IControlRuleRunner
{
    /// <summary>Never throws: every failure is logged (ids only) and sent to Sentry. Idempotent: a repeat adds nothing.</summary>
    Task RunAsync(ControlRuleRun run, CancellationToken ct = default);
}
