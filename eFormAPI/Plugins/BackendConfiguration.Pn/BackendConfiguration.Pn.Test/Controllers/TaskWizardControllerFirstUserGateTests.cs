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
/// The eForm-mismatch repair rewrites a task's Planning and re-points its open cases, so only the
/// tenant's first user may call it. The rest of TaskWizardController stays open to every admin.
/// </summary>
[TestFixture]
public class TaskWizardControllerFirstUserGateTests
{
    private static IEnumerable<string> GatedActions() => typeof(TaskWizardController).GetMethods()
        .Where(m => m.GetCustomAttribute<FirstUserOnlyAttribute>() != null)
        .Select(m => m.Name)
        .OrderBy(n => n, StringComparer.Ordinal);

    [Test]
    public void TheGatedSetIsExactlyRepairEformMismatch()
    {
        Assert.That(GatedActions(), Is.EquivalentTo(new[]
        {
            nameof(TaskWizardController.RepairEformMismatch),
        }), "adding or removing a gate needs a deliberate change here");
    }

    [TestCaseSource(nameof(GatedActions))]
    public async Task AnAdminWhoIsNotTheFirstUser_IsForbidden(string actionName)
    {
        var result = await FirstUserGate.AuthorizeAsync(typeof(TaskWizardController), actionName,
            FirstUserGate.Caller(FirstUserGate.OtherAdminId, FirstUserGate.FirstUserId));

        FirstUserGate.AssertForbidden(result);
    }

    [TestCaseSource(nameof(GatedActions))]
    public async Task TheFirstUser_PassesTheGate(string actionName)
    {
        var result = await FirstUserGate.AuthorizeAsync(typeof(TaskWizardController), actionName,
            FirstUserGate.Caller(FirstUserGate.FirstUserId, FirstUserGate.FirstUserId));

        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task TheOtherTaskWizardRoutes_AreNotGated()
    {
        var result = await FirstUserGate.AuthorizeAsync(typeof(TaskWizardController),
            nameof(TaskWizardController.UpdateTask),
            FirstUserGate.Caller(FirstUserGate.OtherAdminId, FirstUserGate.FirstUserId));

        Assert.That(result, Is.Null);
    }
}
