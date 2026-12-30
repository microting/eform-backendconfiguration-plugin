// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using Grpc.Core;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>A clock that stays where the test put it.</summary>
public sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
{
    public DateTime UtcNow { get; set; } = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);

    public override DateTimeOffset GetUtcNow() => new(UtcNow);
}

/// <summary>Names without the Angular users table or an SDK core.</summary>
public sealed class FakeChemicalNameDirectory : IChemicalNameDirectory
{
    public Task<IReadOnlyDictionary<int, string>> UserNamesAsync(IEnumerable<int> userIds) =>
        Task.FromResult<IReadOnlyDictionary<int, string>>(
            userIds.Where(id => id > 0).Distinct().ToDictionary(id => id, id => $"User {id}"));

    public Task<IReadOnlyDictionary<int, string>> WorkerNamesAsync(IEnumerable<int> sdkSiteIds) =>
        Task.FromResult<IReadOnlyDictionary<int, string>>(
            sdkSiteIds.Where(id => id > 0).Distinct().ToDictionary(id => id, id => $"Worker {id}"));
}

/// <summary>A client stream that yields the given messages, then ends.</summary>
public sealed class FakeAsyncStreamReader<T>(IEnumerable<T> items) : IAsyncStreamReader<T> where T : class
{
    private readonly Queue<T> _items = new(items);

    public T Current { get; private set; } = null!;

    public Task<bool> MoveNext(CancellationToken cancellationToken)
    {
        if (_items.Count == 0)
        {
            return Task.FromResult(false);
        }

        Current = _items.Dequeue();
        return Task.FromResult(true);
    }
}

/// <summary>A server stream that records every message written to it.</summary>
public sealed class FakeServerStreamWriter<T> : IServerStreamWriter<T>
{
    public List<T> Written { get; } = [];

    public WriteOptions? WriteOptions { get; set; }

    public Task WriteAsync(T message)
    {
        Written.Add(message);
        return Task.CompletedTask;
    }

    public Task WriteAsync(T message, CancellationToken cancellationToken) => WriteAsync(message);
}
