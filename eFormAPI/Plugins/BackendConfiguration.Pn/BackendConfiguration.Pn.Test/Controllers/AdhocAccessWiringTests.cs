using System.Linq;
using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// Pins how the Adhoc access gate is wired: <see cref="AdhocAccessFilter"/> plus the plugin policy on the REST
/// controller (decision F1), and NO authorization metadata on the gRPC service - the host maps plugin endpoints
/// without UseAuthorization, so [Authorize] there would fail every call; the actor resolver refuses a caller without
/// a user instead.
/// </summary>
[TestFixture]
public class AdhocAccessWiringTests
{
    [Test]
    public void AdhocController_HasTheAdhocAccessFilter_AndThePluginPolicy()
    {
        var filter = typeof(AdhocController).GetCustomAttributes<TypeFilterAttribute>(inherit: false).SingleOrDefault();
        var authorize = typeof(AdhocController).GetCustomAttributes<AuthorizeAttribute>(inherit: false).Single();

        Assert.That(filter, Is.Not.Null);
        Assert.That(filter!.ImplementationType, Is.EqualTo(typeof(AdhocAccessFilter)));
        Assert.That(authorize.Policy, Is.EqualTo(BackendConfigurationClaims.AccessBackendConfigurationPlugin));
        Assert.That(typeof(AdhocController).GetMethods().Any(m => m.GetCustomAttributes<AllowAnonymousAttribute>().Any()),
            Is.False);
    }

    [Test]
    public void AdhocGrpcService_HasNoEndpointAuthorizationMetadata()
    {
        var type = typeof(AdhocGrpcService);
        var members = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Cast<MemberInfo>().Append(type);

        Assert.That(members.SelectMany(m => m.GetCustomAttributes(inherit: false))
            .OfType<IAuthorizeData>(), Is.Empty);
        Assert.That(members.SelectMany(m => m.GetCustomAttributes(inherit: false))
            .OfType<IAllowAnonymous>(), Is.Empty);
    }
}
