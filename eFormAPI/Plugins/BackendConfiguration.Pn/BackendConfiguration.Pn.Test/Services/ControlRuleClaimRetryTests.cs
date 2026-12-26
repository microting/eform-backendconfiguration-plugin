#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore.Storage;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Part 4b final review I2(b): a follow-up's claim that fails on a Galera certification failure or a deadlock (MariaDB
/// 1213), which can come with no rival, is tried once more; a second such failure, or another error, is a lost claim.
/// </summary>
[TestFixture]
public class ControlRuleClaimRetryTests
{
    private BackendConfigurationPnDbContext _db = null!;

    [SetUp]
    public void SetUp() =>
        _db = new BackendConfigurationPnDbContext(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseInMemoryDatabase($"claim-retry-{Guid.NewGuid()}").Options);

    [TearDown]
    public void TearDown() => _db.Dispose();

    private ControlRuleConsequences Sut(Func<ControlRuleHit, DateTime, Task<bool>> attempt) =>
        new(_db, Substitute.For<IEFormCoreService>(), Substitute.For<IBackendConfigurationAdhocService>(),
            Substitute.For<IWorkerTagMembershipService>(), NullLogger<ControlRuleConsequences>.Instance)
        {
            ClaimAttempt = attempt
        };

    /// <summary>A MySqlException with <paramref name="code"/>, as the driver throws it (its constructors are internal).</summary>
    private static MySqlException MySqlError(MySqlErrorCode code)
    {
        var ctor = typeof(MySqlException).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(x => x.GetParameters() is { Length: > 0 } p && p[0].ParameterType == typeof(MySqlErrorCode))
            .OrderBy(x => x.GetParameters().Length)
            .First();
        var args = ctor.GetParameters().Select((p, i) => i == 0 ? code
            : p.ParameterType == typeof(string) ? "test" : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        var e = (MySqlException)ctor.Invoke(args);
        Assert.That(e.ErrorCode, Is.EqualTo(code), "arrange: the driver's exception carries the code");
        return e;
    }

    private static readonly ControlRuleHit Hit = new() { Id = 7, MicrotingSdkCaseId = 70, Version = 1 };

    [Test]
    public async Task Claim_CertificationFailureThenWin_TriedOnce_Claimed()
    {
        var calls = 0;
        var sut = Sut((_, _) => ++calls == 1 ? throw MySqlError(MySqlErrorCode.LockDeadlock) : Task.FromResult(true));

        Assert.That(await sut.TryClaimAsync(Hit, DateTime.UtcNow), Is.True);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task Claim_CertificationFailureWrappedByTheExecutionStrategy_TriedOnce()
    {
        var calls = 0;
        var sut = Sut((_, _) => ++calls == 1
            ? throw new RetryLimitExceededException("gave up", MySqlError(MySqlErrorCode.LockDeadlock))
            : Task.FromResult(true));

        Assert.That(await sut.TryClaimAsync(Hit, DateTime.UtcNow), Is.True);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task Claim_TwoCertificationFailures_Lost_NoThirdTry()
    {
        var calls = 0;
        var sut = Sut((_, _) =>
        {
            calls++;
            throw MySqlError(MySqlErrorCode.LockDeadlock);
        });

        Assert.That(await sut.TryClaimAsync(Hit, DateTime.UtcNow), Is.False);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task Claim_ConflictAfterTheRetry_RivalHasIt_False()
    {
        var calls = 0;
        var sut = Sut((_, _) => ++calls == 1 ? throw MySqlError(MySqlErrorCode.LockDeadlock) : Task.FromResult(false));

        Assert.That(await sut.TryClaimAsync(Hit, DateTime.UtcNow), Is.False, "the rival's claim landed: not this one's");
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public async Task Claim_OtherError_NotRetried_Lost()
    {
        var calls = 0;
        var sut = Sut((_, _) =>
        {
            calls++;
            throw MySqlError(MySqlErrorCode.LockWaitTimeout);
        });

        Assert.That(await sut.TryClaimAsync(Hit, DateTime.UtcNow), Is.False);
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void IsWriteConflict_OnlyMariaDb1213_InTheChain()
    {
        Assert.That(ControlRuleConsequences.IsWriteConflict(MySqlError(MySqlErrorCode.LockDeadlock)), Is.True);
        Assert.That(ControlRuleConsequences.IsWriteConflict(
            new InvalidOperationException("outer", MySqlError(MySqlErrorCode.LockDeadlock))), Is.True);
        Assert.That(ControlRuleConsequences.IsWriteConflict(MySqlError(MySqlErrorCode.DuplicateKeyEntry)), Is.False);
        Assert.That(ControlRuleConsequences.IsWriteConflict(new InvalidOperationException("x")), Is.False);
        Assert.That(ControlRuleConsequences.IsWriteConflict(null), Is.False);
    }
}
