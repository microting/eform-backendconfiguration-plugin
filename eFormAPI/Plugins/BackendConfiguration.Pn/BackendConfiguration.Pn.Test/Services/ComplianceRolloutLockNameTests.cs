using BackendConfiguration.Pn.Services.ComplianceRollouts;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ComplianceRolloutLockNameTests
{
    [Test]
    public void FolderLockName_ShortDatabase_IsPrefixAndName() =>
        Assert.That(ComplianceRolloutService.FolderLockNameFor("420_SDK"), Is.EqualTo("crlog:420_SDK"));

    [Test]
    public void FolderLockName_LongDatabase_IsStableHashWithin64()
    {
        var database = "420_eform-backend-configuration-plugin-" + new string('x', 40);

        var name = ComplianceRolloutService.FolderLockNameFor(database);

        Assert.That(name, Has.Length.LessThanOrEqualTo(64));
        Assert.That(name, Does.StartWith("crlog:"));
        Assert.That(name, Has.Length.EqualTo(6 + 32));
        Assert.That(ComplianceRolloutService.FolderLockNameFor(database), Is.EqualTo(name), "stable");
        Assert.That(ComplianceRolloutService.FolderLockNameFor(database + "y"), Is.Not.EqualTo(name));
    }

    [Test]
    public void FolderLockName_Exactly64_IsKept()
    {
        var database = new string('d', 64 - "crlog:".Length);
        Assert.That(ComplianceRolloutService.FolderLockNameFor(database), Is.EqualTo("crlog:" + database));
    }
}
