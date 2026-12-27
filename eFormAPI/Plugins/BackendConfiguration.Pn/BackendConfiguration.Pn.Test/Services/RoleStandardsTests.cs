using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceRoleRights;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// R17b (spec 2026-12-27-compliance-r17-role-rights-design.md): the standards map keyed by role key, the effective
/// value, and the value a sync writes. Pure, so it lives in the unit suite.
/// </summary>
[TestFixture]
public class RoleStandardsTests
{
    private const string Adhoc = WorkerFunctionNames.Adhoc;
    private const string Archive = WorkerFunctionNames.Archive;
    private const string Chemical = WorkerFunctionNames.Chemical;

    private static readonly string[] SeededKeys =
        ["owner", "production-manager", "operations-manager", "section-manager", "employee", "apprentice"];

    [Test]
    public void EverySeededKey_HasAStandard_AndNoOtherKeyDoes()
    {
        Assert.That(RoleStandards.RoleKeys, Is.EquivalentTo(SeededKeys));
        Assert.That(SeededKeys.Select(RoleStandards.For), Is.All.Not.Null);
    }

    [TestCase("owner", new[] { Adhoc, Archive, Chemical })]
    [TestCase("production-manager", new[] { Adhoc, Archive, Chemical })]
    [TestCase("operations-manager", new[] { Adhoc, Archive, Chemical })]
    [TestCase("section-manager", new[] { Adhoc, Chemical })]
    [TestCase("employee", new[] { Adhoc })]
    [TestCase("apprentice", new[] { Adhoc })]
    public void TheStandards_AreTheConfirmedOnes(string key, string[] functions) =>
        Assert.That(RoleStandards.For(key), Is.EquivalentTo(functions));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("leader")]
    [TestCase("Owner")]
    public void AnUnknownKey_HasNoStandard(string? key) => Assert.That(RoleStandards.For(key), Is.Null);

    [Test]
    public void TheStandards_OnlyNameWritableFunctions() =>
        Assert.That(SeededKeys.SelectMany(k => RoleStandards.For(k)!).Distinct(), Is.SubsetOf(WorkerFunctionNames.Writable));

    // ------------------------------------------------------------------ the effective value

    [TestCase(true)]
    [TestCase(false)]
    public void Effective_SwitchOff_IsTodaysFlag(bool flag)
    {
        var standard = RoleStandards.For("owner");
        Assert.That(RoleStandards.Effective(Archive, flag, switchOn: false, standard, ownChoice: !flag), Is.EqualTo(flag));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Effective_NoRole_IsTodaysFlag(bool flag) =>
        Assert.That(RoleStandards.Effective(Archive, flag, switchOn: true, standard: null, ownChoice: null), Is.EqualTo(flag));

    [Test]
    public void Effective_OwnChoice_WinsOverTheStandard()
    {
        var employee = RoleStandards.For("employee");
        Assert.That(RoleStandards.Effective(Archive, false, true, employee, ownChoice: true), Is.True);
        Assert.That(RoleStandards.Effective(Adhoc, true, true, employee, ownChoice: false), Is.False);
    }

    [Test]
    public void Effective_NoOwnChoice_IsTheStandard()
    {
        var employee = RoleStandards.For("employee");
        Assert.That(RoleStandards.Effective(Adhoc, false, true, employee, ownChoice: null), Is.True);
        Assert.That(RoleStandards.Effective(Archive, true, true, employee, ownChoice: null), Is.False);
    }

    // ------------------------------------------------------------------ what a sync writes

    private static readonly IReadOnlySet<string> Owner = RoleStandards.For("owner")!;
    private static readonly IReadOnlySet<string> Employee = RoleStandards.For("employee")!;

    [Test]
    public void SwitchOn_AFlagOn_StaysOn_EvenWhereTheStandardIsOff() =>
        Assert.That(RoleStandards.Target(Archive, flag: true, ownChoice: null, before: null, Employee), Is.True);

    [Test]
    public void SwitchOn_AFlagOff_WhereTheStandardIsOn_IsAGain() =>
        Assert.That(RoleStandards.Target(Archive, flag: false, ownChoice: null, before: null, Owner), Is.True);

    [TestCase(true)]
    [TestCase(false)]
    public void SwitchOn_IgnoresOwnChoices_TheyAreStoredAfreshFromTheFlags(bool ownChoice)
    {
        Assert.That(RoleStandards.Target(Archive, flag: false, ownChoice, before: null, Owner), Is.True, "a gain");
        Assert.That(RoleStandards.Target(Archive, flag: false, ownChoice, before: null, Employee), Is.False);
        Assert.That(RoleStandards.Target(Archive, flag: true, ownChoice, before: null, Employee), Is.True, "no loss");
    }

    [Test]
    public void RoleChange_AFunctionWithoutOwnChoice_FollowsTheNewStandard()
    {
        Assert.That(RoleStandards.Target(Archive, flag: false, ownChoice: null, before: Employee, Owner), Is.True);
        Assert.That(RoleStandards.Target(Archive, flag: true, ownChoice: null, before: Owner, Employee), Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RoleChange_AnOwnChoice_Stays(bool flag)
    {
        Assert.That(RoleStandards.Target(Archive, flag, ownChoice: flag, before: Employee, Owner), Is.EqualTo(flag));
        Assert.That(RoleStandards.Target(Archive, flag, ownChoice: !flag, before: Employee, Owner), Is.EqualTo(flag),
            "a flag that no longer matches its own choice was changed elsewhere: kept");
    }

    [Test]
    public void RoleChange_AFlagChangedElsewhere_IsKept()
    {
        // Employee: Arkiv off by standard, but someone turned it on on the old page, no own choice stored.
        Assert.That(RoleStandards.Target(Archive, flag: true, ownChoice: null, before: Employee, Employee), Is.True);
        // Owner: Kemi on by standard, but Kemi › Rettigheder took it away; the new role (employee) has it off anyway.
        Assert.That(RoleStandards.Target(Chemical, flag: false, ownChoice: null, before: Owner, Owner), Is.False);
    }
}
