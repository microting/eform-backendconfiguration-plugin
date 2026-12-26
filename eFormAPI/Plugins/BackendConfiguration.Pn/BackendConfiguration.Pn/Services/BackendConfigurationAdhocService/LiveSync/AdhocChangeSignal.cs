#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Hubs;
using Microsoft.Extensions.Logging;

/// <summary>
/// Scoped: collects the audience before a write and the changed ids after it, and on flush sends each task to the union
/// of who saw it before and who sees it now (a reassign reaches the old and the new assignee; a delete reaches everyone
/// who held the task). A task moved to another property also gets <c>removed</c> for its old property, to that
/// property's web group and the sites that lost it; those batches go first. The gate is read once per scope; off,
/// nothing is queried or sent. A failure is logged, never thrown: the write has already succeeded.
/// </summary>
public sealed class AdhocChangeSignal(
    IAdhocLiveSyncGate gate,
    IAdhocAudienceResolver resolver,
    IEnumerable<IAdhocChangeSink> sinks,
    ILogger<AdhocChangeSignal> logger) : IAdhocChangeSignal
{
    private readonly IReadOnlyList<IAdhocChangeSink> _sinks = sinks.ToList();
    private readonly Dictionary<int, AdhocAudience> _before = new();
    private readonly Dictionary<int, string> _changed = new();
    private bool? _enabled;

    public async Task BeforeAsync(IReadOnlyCollection<int> taskIds)
    {
        if (!await IsEnabledAsync())
        {
            return;
        }

        var missing = taskIds.Where(id => !_before.ContainsKey(id)).Distinct().ToList();
        if (missing.Count == 0)
        {
            return;
        }

        try
        {
            foreach (var (id, audience) in await resolver.ResolveAsync(missing))
            {
                _before[id] = audience;
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Adhoc live sync: resolving the audience before a write of tasks {TaskIds} failed",
                missing);
        }
    }

    public void Changed(IReadOnlyCollection<int> taskIds, string kind = AdhocChangeKinds.Changed)
    {
        if (_enabled == false)
        {
            return;
        }

        foreach (var id in taskIds)
        {
            if (kind == AdhocChangeKinds.Removed || !_changed.ContainsKey(id))
            {
                _changed[id] = kind;
            }
        }
    }

    public async Task FlushAsync()
    {
        try
        {
            if (_changed.Count == 0 || !await IsEnabledAsync())
            {
                return;
            }

            var batches = await BuildBatchesAsync();
            if (batches.Count == 0)
            {
                return;
            }

            foreach (var sink in _sinks)
            {
                try
                {
                    await sink.PublishAsync(batches);
                }
                catch (Exception e)
                {
                    logger.LogWarning(e, "Adhoc live sync: sink {Sink} failed", sink.GetType().Name);
                }
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Adhoc live sync: resolving the audience after a write of tasks {TaskIds} failed",
                _changed.Keys.ToList());
        }
        finally
        {
            _before.Clear();
            _changed.Clear();
        }
    }

    private async Task<List<AdhocChangeBatch>> BuildBatchesAsync()
    {
        var after = await resolver.ResolveAsync(_changed.Keys.ToList());
        var tasks = new List<(int TaskId, int PropertyId, IEnumerable<int> Sites, string Kind)>();
        foreach (var (id, kind) in _changed)
        {
            after.TryGetValue(id, out var now);
            _before.TryGetValue(id, out var then);
            // An id with no row at all (now or before) has no property to address; nobody can hold it.
            if ((now ?? then) is not { } known)
            {
                continue;
            }

            tasks.Add((id, known.PropertyId,
                (now?.SiteIds ?? Enumerable.Empty<int>()).Concat(then?.SiteIds ?? Enumerable.Empty<int>()), kind));

            // Moved to another property: the old property's web group (and the sites that no longer see it) hold a
            // task that left their view, so they get "removed" for the old property. Sites that still see it hear
            // of it through the new property's hint above.
            if (now is not null && then is not null && now.PropertyId != then.PropertyId)
            {
                tasks.Add((id, then.PropertyId, then.SiteIds.Except(now.SiteIds), AdhocChangeKinds.Removed));
            }
        }

        // "removed" first: a connection that hears of a moved task on both properties ends on the new property's
        // hint, never on the old property's removal (one connection receives the sends in order).
        return tasks
            .GroupBy(t => (t.PropertyId, t.Kind))
            .OrderBy(g => g.Key.Kind == AdhocChangeKinds.Removed ? 0 : 1)
            .ThenBy(g => g.Key.PropertyId).ThenBy(g => g.Key.Kind, StringComparer.Ordinal)
            .Select(g => new AdhocChangeBatch(g.Key.PropertyId, g.Select(t => t.TaskId).Order().ToList(),
                g.SelectMany(t => t.Sites).ToHashSet(), g.Key.Kind))
            .ToList();
    }

    private async Task<bool> IsEnabledAsync()
    {
        if (_enabled is { } known)
        {
            return known;
        }

        try
        {
            _enabled = await gate.IsEnabledAsync();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Adhoc live sync: reading the gate failed; no hints in this request");
            _enabled = false;
        }

        return _enabled.Value;
    }
}
