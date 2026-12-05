using BackendConfiguration.Pn.Infrastructure.Helpers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The login user's phone (#1560): E.164 as the host's ContactVerificationService.ToE164 reads it,
/// and when a worker save may overwrite it. No database needed.
/// </summary>
[TestFixture]
public class BackendConfigurationUserPhoneTests
{
    [TestCase("12345678", "+4512345678")]
    [TestCase("12 34 56 78", "+4512345678")]
    [TestCase(" +45 12-34-56-78 ", "+4512345678")]
    [TestCase("004512345678", "+4512345678")]
    [TestCase("+4912345678", "+4912345678")]
    [TestCase("01234567", "01234567")]
    [TestCase("1234", "1234")]
    [TestCase("not a number", "not a number")]
    [TestCase("  ", null)]
    [TestCase(null, null)]
    public void NormalizedUserPhone_ReadsLikeTheHost(string? typed, string? expected)
    {
        Assert.That(BackendConfigurationAssignmentWorkerServiceHelper.NormalizedUserPhone(typed), Is.EqualTo(expected));
    }

    [TestCase("12345678", "12345678", "+4599887766", null, TestName = "unchanged worker phone leaves the user's")]
    [TestCase("12345678", "12 34 56 78", "+4599887766", null, TestName = "same number in another format is unchanged")]
    [TestCase("12345678", "12345678", null, "+4512345678", TestName = "unchanged but the user has none: filled")]
    [TestCase("12345678", "12345678", "", "+4512345678", TestName = "unchanged but the user's is empty: filled")]
    [TestCase("12345678", "87654321", "+4512345678", "+4587654321", TestName = "changed: new E.164")]
    [TestCase("12345678", "", "+4512345678", "", TestName = "cleared: empty string")]
    [TestCase(null, "", null, null, TestName = "nothing before, nothing now: left alone")]
    [TestCase(null, "12345678", "+4599887766", "+4512345678", TestName = "new worker number overwrites")]
    public void UserPhoneToWrite(string? previousWorkerPhone, string? submitted, string? currentUserPhone, string? expected)
    {
        Assert.That(
            BackendConfigurationAssignmentWorkerServiceHelper.UserPhoneToWrite(previousWorkerPhone, submitted, currentUserPhone),
            Is.EqualTo(expected));
    }
}
