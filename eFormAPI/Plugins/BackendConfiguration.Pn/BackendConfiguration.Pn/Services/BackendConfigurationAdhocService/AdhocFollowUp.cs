#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Linq.Expressions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// Follow-up tasks from inspections (phase 6, "Opfølgning fra kontrol"). The M6 control module creates them through
/// <see cref="IBackendConfigurationAdhocService.CreateFollowUp"/>; the inspection is the task's SourceRef.
/// </summary>
public static class AdhocFollowUp
{
    /// <summary>The creator name stamped on every follow-up and on its Created event.</summary>
    public const string CreatorName = "Kontrol i AppM6";

    /// <summary>The SourceRef column width.</summary>
    public const int SourceRefMaxLength = 64;

    /// <summary>The Title column width.</summary>
    public const int TitleMaxLength = 250;

    /// <summary>The CreatedByName column width.</summary>
    public const int CreatorNameMaxLength = 250;

    /// <summary>
    /// "Snarest" as SQL: an open control follow-up without a deadline. It sorts before every other task and is never
    /// overdue (it has no deadline). A done or archived follow-up is no longer Snarest.
    /// </summary>
    public static readonly Expression<Func<AdhocTaskEntity, bool>> IsAsapExpression = t =>
        t.Source == AdhocTaskSource.Control && t.DeadlineDate == null && t.Deadline == null
        && t.Status != AdhocTaskStatus.Done && t.Status != AdhocTaskStatus.Archived && !t.Completed && !t.Archived;

    private static readonly Func<AdhocTaskEntity, bool> IsAsapCompiled = IsAsapExpression.Compile();

    /// <summary><see cref="IsAsapExpression"/> for a loaded row.</summary>
    public static bool IsAsap(AdhocTaskEntity task) => IsAsapCompiled(task);
}
