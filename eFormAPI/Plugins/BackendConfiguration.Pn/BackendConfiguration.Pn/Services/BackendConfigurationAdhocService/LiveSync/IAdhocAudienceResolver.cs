#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Which app sites see an adhoc task: the app visibility rule (VisibleTasksAsync, App branch) inverted.</summary>
public interface IAdhocAudienceResolver
{
    /// <summary>
    /// Keyed by task id. An id with no task row is absent; a removed task maps to an empty audience that still carries
    /// its property.
    /// </summary>
    Task<IReadOnlyDictionary<int, AdhocAudience>> ResolveAsync(IReadOnlyCollection<int> taskIds,
        CancellationToken ct = default);
}
