/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
*/

namespace BackendConfiguration.Pn.Integration.Test;

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;

/// <summary>
/// The notification dashboard shows every worker's reminders and devices, so <see cref="NotificationLogController"/>
/// is admin-only as a whole class. Evaluates the controller's [Authorize] data as MVC's AuthorizeFilter does, for a
/// `user` and an `admin` principal (same approach as TaskListControllerAuthorizationTests; no host needed).
/// </summary>
[TestFixture]
public class NotificationLogControllerAuthorizationTests
{
    private IAuthorizationService _authorizationService = null!;
    private IAuthorizationPolicyProvider _policyProvider = null!;
    private ServiceProvider _serviceProvider = null!;

    [OneTimeSetUp]
    public void BuildAuthorization()
    {
        _serviceProvider = new ServiceCollection().AddLogging().AddAuthorizationCore().BuildServiceProvider();
        _authorizationService = _serviceProvider.GetRequiredService<IAuthorizationService>();
        _policyProvider = new DefaultAuthorizationPolicyProvider(Options.Create(new AuthorizationOptions()));
    }

    [OneTimeTearDown]
    public void DisposeAuthorization() => _serviceProvider.Dispose();

    private static IEnumerable<MethodInfo> Actions() =>
        typeof(NotificationLogController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);

    private static IEnumerable<TestCaseData> ActionCases() =>
        Actions().Select(a => new TestCaseData(a.Name).SetName($"NotificationLog_AdminOnly_{a.Name}"));

    [Test]
    public void TheControllerIsAdminOnly_AndServesTheNotificationLogRoutes()
    {
        Assert.That(typeof(NotificationLogController).GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Roles),
            Is.EqualTo(new[] { EformRole.Admin }));
        Assert.That(typeof(NotificationLogController).GetCustomAttribute<RouteAttribute>()!.Template,
            Is.EqualTo("api/backend-configuration-pn/notification-log"));
        Assert.That(Actions().Select(a => a.GetCustomAttributes<HttpMethodAttribute>().Single())
                .Select(h => $"{h.HttpMethods.Single()} {h.Template}"),
            Is.EquivalentTo(new[]
            {
                "POST index", "POST summary", "GET status", "GET devices", "GET filter-options",
                "POST send-log/index", "POST send-log/silent-summary", "GET send-log/filter-options",
                "GET send-log/{id:long}"
            }));
        Assert.That(typeof(NotificationLogController).GetCustomAttributes<AllowAnonymousAttribute>(), Is.Empty);
        Assert.That(Actions().SelectMany(a => a.GetCustomAttributes<AllowAnonymousAttribute>()), Is.Empty);
        Assert.That(Actions().SelectMany(a => a.GetCustomAttributes<AuthorizeAttribute>()), Is.Empty,
            "no action-level [Authorize] that could be mistaken for a relaxation");
    }

    [TestCaseSource(nameof(ActionCases))]
    public async Task EveryAction_RejectsAUser_AndAcceptsAnAdmin(string actionName)
    {
        var action = typeof(NotificationLogController).GetMethod(actionName)!;
        Assert.That(await IsAllowed(action, EformRole.User), Is.False);
        Assert.That(await IsAllowed(action, EformRole.Admin), Is.True);
    }

    private async Task<bool> IsAllowed(MethodInfo action, string role)
    {
        var authorizeData = typeof(NotificationLogController).GetCustomAttributes(true).OfType<IAuthorizeData>()
            .Concat(action.GetCustomAttributes(true).OfType<IAuthorizeData>())
            .ToList();
        var policy = await AuthorizationPolicy.CombineAsync(_policyProvider, authorizeData);
        Assert.That(policy, Is.Not.Null);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, $"{role}@test.com"), new Claim(ClaimTypes.Role, role)], "Test"));
        return (await _authorizationService.AuthorizeAsync(principal, null, policy!)).Succeeded;
    }
}
