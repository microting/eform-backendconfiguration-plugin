#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System.Collections.Generic;

/// <summary>A delta <c>ListTasks</c> answer (spec §10.1).</summary>
public sealed class AdhocTaskDeltaModel
{
    /// <summary>Visible tasks changed since the cursor (minus the overlap); every visible task on a full resync.</summary>
    public List<AdhocTaskModel> Tasks { get; set; } = [];

    /// <summary>Tasks soft-deleted since the cursor on the caller's properties (decision G8: may hold extra ids).</summary>
    public List<int> RemovedTaskIds { get; set; } = [];

    /// <summary>The caller's whole visible set: the client drops every cached id not in it.</summary>
    public List<int> VisibleTaskIds { get; set; } = [];

    /// <summary>UTC ticks taken before the read, as an invariant decimal string.</summary>
    public string NextCursor { get; set; } = "";

    public bool FullResync { get; set; }
}
