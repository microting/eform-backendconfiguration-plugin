// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.LegacyChemicalCleanupService;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Core.CaseDelete reports a refused delete as false, and its "parsing in
/// progress" retry loop can run for hours. The legacy cleanup must see both as
/// a failed item instead of a deleted one. Needs no database; it lives here so
/// it runs in the same CI step as LegacyChemicalCleanupServiceTests.
/// </summary>
[TestFixture]
public class LegacyChemicalSdkOperationsTests
{
    [Test]
    public void EnsureCaseDeleted_FalseResult_Throws() =>
        Assert.That(async () => await LegacyChemicalSdkOperations.EnsureCaseDeletedAsync(
                Task.FromResult(false), 42, TimeSpan.FromSeconds(5)),
            Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("42"));

    [Test]
    public async Task EnsureCaseDeleted_NoAnswerWithinTheTimeout_Throws()
    {
        var call = LegacyChemicalSdkOperations.EnsureCaseDeletedAsync(
            new TaskCompletionSource<bool>().Task, 42, TimeSpan.FromMilliseconds(50));

        // Bounds the test itself: an unbounded wait would hang here forever.
        var finished = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.That(finished, Is.SameAs(call), "EnsureCaseDeletedAsync did not give up within 10 s");
        Assert.That(async () => await call, Throws.InstanceOf<TimeoutException>());
    }

    [Test]
    public void EnsureCaseDeleted_TrueResult_Completes() =>
        Assert.That(async () => await LegacyChemicalSdkOperations.EnsureCaseDeletedAsync(
                Task.FromResult(true), 42, TimeSpan.FromSeconds(5)),
            Throws.Nothing);
}
