// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.TaskUpdateCompletionService;

public class TaskUpdateCompletionService : ITaskUpdateCompletionService
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<bool>> _pending = new();

    public void Register(int userId)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[userId] = tcs;
    }

    public void Complete(int userId)
    {
        if (_pending.TryRemove(userId, out var tcs))
        {
            tcs.TrySetResult(true);
        }
    }

    public async Task WaitForCompletionAsync(int userId, TimeSpan timeout)
    {
        if (!_pending.TryGetValue(userId, out var tcs))
        {
            // No pending update for this user — proceed immediately
            return;
        }

        try
        {
            await tcs.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Fallback: the handler took too long; proceed with whatever is in the DB
            _pending.TryRemove(userId, out _);
        }
    }
}
