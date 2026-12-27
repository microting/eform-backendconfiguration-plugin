#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>"Medarbejdere › Opsætning" (R12): which cell is locked, and the request's validation.</summary>
[TestFixture]
public class WorkerFunctionRulesTests
{
    private static readonly WorkerFunctionRules.Facts Open = new(HasProperty: true, HasOpenAdhocTasks: false,
        HasLoginEmail: true, IsChemicalAdmin: false, HasOtherChemicalRights: false);

    [Test]
    public void AnOpenWorker_HasNoLock()
    {
        foreach (var fn in WorkerFunctionNames.Writable)
        {
            Assert.That(WorkerFunctionRules.Lock(fn, true, Open), Is.Null, fn);
            Assert.That(WorkerFunctionRules.Lock(fn, false, Open), Is.Null, fn);
        }
    }

    [Test]
    public void EachRule_LocksOnlyTheChangeItGuards()
    {
        Assert.Multiple(() =>
        {
            var noProperty = Open with { HasProperty = false };
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Adhoc, true, noProperty), Is.EqualTo(ComplianceWorkerErrors.FunctionsNoProperty));
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Adhoc, false, noProperty), Is.Null, "taking Adhoc away needs no property");
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Chemical, true, noProperty), Is.EqualTo(ComplianceWorkerErrors.FunctionsNoProperty));

            var openTasks = Open with { HasOpenAdhocTasks = true };
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Adhoc, false, openTasks), Is.EqualTo(ComplianceWorkerErrors.FunctionsAdhocOpenTasks));
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Adhoc, true, openTasks), Is.Null);

            var noLogin = Open with { HasLoginEmail = false };
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Archive, true, noLogin), Is.EqualTo(ComplianceWorkerErrors.FunctionsArchiveNeedsLogin));
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Archive, false, noLogin), Is.Null);

            var admin = Open with { IsChemicalAdmin = true };
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Chemical, false, admin), Is.EqualTo(ComplianceWorkerErrors.FunctionsChemicalAdmin));
            Assert.That(WorkerFunctionRules.LockOfCell(WorkerFunctionNames.Chemical, true, admin), Is.EqualTo(ComplianceWorkerErrors.FunctionsChemicalAdmin),
                "the cell is on, so its one change is off");
            Assert.That(WorkerFunctionRules.LockOfCell(WorkerFunctionNames.Chemical, false, admin), Is.Null);

            var otherRights = Open with { HasOtherChemicalRights = true };
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Chemical, false, otherRights),
                Is.EqualTo(ComplianceWorkerErrors.FunctionsChemicalRights), "Remove, Stock and ManageLocations work without View");
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Chemical, true, otherRights), Is.Null);
            Assert.That(WorkerFunctionRules.Lock(WorkerFunctionNames.Chemical, false, otherRights with { IsChemicalAdmin = true }),
                Is.EqualTo(ComplianceWorkerErrors.FunctionsChemicalAdmin), "Admin is named first");
        });
    }

    [TestCase(null, false)]
    [TestCase(" ", false)]
    [TestCase("1234_invalid@example.com", false)]
    [TestCase("mette@example.com", true)]
    public void IsLoginEmail(string? email, bool expected) =>
        Assert.That(WorkerFunctionRules.IsLoginEmail(email), Is.EqualTo(expected));

    private static WorkerFunctionChange Change(int siteId, string fn, bool value = true) => new() { SiteId = siteId, Fn = fn, Value = value };

    [Test]
    public void Validate_RefusesTheWholeRequest()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WorkerFunctionRules.Validate(null), Is.EqualTo(new[] { ComplianceWorkerErrors.FunctionsNothingChanged }));
            Assert.That(WorkerFunctionRules.Validate([]), Is.EqualTo(new[] { ComplianceWorkerErrors.FunctionsNothingChanged }));
            Assert.That(WorkerFunctionRules.Validate([Change(1, "timeRegistration")]), Is.EqualTo(new[] { ComplianceWorkerErrors.FunctionsNotWritable }));
            Assert.That(WorkerFunctionRules.Validate([Change(1, "adhoc"), Change(1, "adhoc", false)]),
                Is.EqualTo(new[] { ComplianceWorkerErrors.FunctionsDuplicateCell }));
            var tooMany = Enumerable.Range(1, WorkerFunctionRules.MaxChanges + 1).Select(i => Change(i, "adhoc")).ToList();
            Assert.That(WorkerFunctionRules.Validate(tooMany), Is.EqualTo(new[] { ComplianceWorkerErrors.FunctionsTooManyChanges }));
            Assert.That(WorkerFunctionRules.Validate([Change(1, "adhoc"), Change(1, "archive"), Change(2, "chemical", false)]), Is.Empty);
        });
    }
}
