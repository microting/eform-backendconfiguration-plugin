#nullable enable
using BackendConfiguration.Pn.Services.TailBite;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.TailBite;

/// <summary>The refusal of a rename or move of an area another module also uses.</summary>
[TestFixture]
public class TailBiteSharedAreaMessageTests
{
    [Test]
    public void Message_NamesModulesInEnumOrder()
    {
        var e = new TailBiteSharedAreaException([LocationModule.TankTasks, LocationModule.Chemicals, LocationModule.Compliance,
            LocationModule.Adhoc, LocationModule.Chemicals]);

        Assert.That(e.Message, Is.EqualTo(
            "The area is also used in Compliance, Kemi, Adhoc, Flydelag. Rename or delete it under Compliance (ny) › Områder."));
        Assert.That(e.Modules, Is.EqualTo(new[] { LocationModule.Compliance, LocationModule.Chemicals, LocationModule.Adhoc,
            LocationModule.TankTasks }));
        Assert.That(e, Is.InstanceOf<TailBiteConflictException>(), "answered like every other conflict");
        Assert.That(new TailBiteSharedAreaException([LocationModule.Compliance]).Message, Is.EqualTo(
            "The area is also used in Compliance. Rename or delete it under Compliance (ny) › Områder."));
    }
}
