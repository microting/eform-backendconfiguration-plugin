// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// TODO(#1425): remove with the [FirstUserOnly] on TailBiteSetupController.SetManager once the owner opens tail-bite
/// manager setup to other admins.
/// </summary>
[TestFixture]
public class TailBiteSetupControllerFirstUserGateTests
{
    private const int FirstUserId = 1;
    private const int OtherAdminId = 7;

    private static IEnumerable<string> GatedActions() => typeof(TailBiteSetupController).GetMethods()
        .Where(m => m.GetCustomAttribute<FirstUserOnlyAttribute>() != null)
        .Select(m => m.Name)
        .OrderBy(n => n, StringComparer.Ordinal);

    [Test]
    public void TheGatedSetIsExactlySetManager()
    {
        Assert.That(GatedActions(), Is.EquivalentTo(new[]
        {
            nameof(TailBiteSetupController.SetManager),
        }), "adding or removing a gate needs a deliberate change here");
    }

    [TestCaseSource(nameof(GatedActions))]
    public async Task AnAdminWhoIsNotTheFirstUser_IsForbidden(string actionName)
    {
        var result = await FirstUserGate.AuthorizeAsync(typeof(TailBiteSetupController), actionName,
            FirstUserGate.Caller(OtherAdminId, FirstUserId));

        FirstUserGate.AssertForbidden(result);
    }

    [TestCaseSource(nameof(GatedActions))]
    public async Task TheFirstUser_PassesTheGate(string actionName)
    {
        var result = await FirstUserGate.AuthorizeAsync(typeof(TailBiteSetupController), actionName,
            FirstUserGate.Caller(FirstUserId, FirstUserId));

        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task AReadRoute_IsNotGated()
    {
        var result = await FirstUserGate.AuthorizeAsync(typeof(TailBiteSetupController),
            nameof(TailBiteSetupController.GetTree), FirstUserGate.Caller(OtherAdminId, FirstUserId));

        Assert.That(result, Is.Null);
    }
}
