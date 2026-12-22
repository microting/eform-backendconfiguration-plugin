using BackendConfiguration.Pn.Services.ControlRules;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class RuleActionValueTests
{
    [TestCase("7", 7, null, false)]
    [TestCase("1", 1, null, false)]
    [TestCase("365", 365, null, false)]
    [TestCase("7;g=12;u=1", 7, 12, true)]
    [TestCase("3;u=1", 3, null, true)]
    [TestCase("30;g=5", 30, 5, false)]
    [TestCase("007", 7, null, false)]
    [TestCase("007;g=012;u=1", 7, 12, true)]
    public void Parse_Accepted(string value, int days, int? group, bool urgent)
    {
        Assert.That(RuleActionValue.TryParse(value, out var r), Is.True);
        Assert.That(r, Is.EqualTo(new RuleActionValue(days, group, urgent)));
    }

    [Test]
    public void Parse_Exactly255Chars_Accepted()
    {
        var days = new string('0', 254) + "7";
        var group = "7;g=" + new string('0', 249) + "12";
        Assert.That(days.Length, Is.EqualTo(255));
        Assert.That(group.Length, Is.EqualTo(255));
        Assert.That(RuleActionValue.TryParse(days, out var a), Is.True);
        Assert.That(a, Is.EqualTo(new RuleActionValue(7, null, false)));
        Assert.That(RuleActionValue.TryParse(group, out var b), Is.True);
        Assert.That(b, Is.EqualTo(new RuleActionValue(7, 12, false)));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("0")]
    [TestCase("000")]
    [TestCase("366")]
    [TestCase("+7")]
    [TestCase(" 7")]
    [TestCase("3,5")]
    [TestCase("7;u=1;g=12")]
    [TestCase("7;u=0")]
    [TestCase("7;g=0")]
    [TestCase("7;g=")]
    [TestCase("7;x=1")]
    [TestCase("7;g=12;u=1;")]
    [TestCase("7;g=99999999999")]
    [TestCase("7\n")]
    public void Parse_Refused(string? value)
    {
        Assert.That(RuleActionValue.TryParse(value, out _), Is.False);
    }

    [Test]
    public void Parse_256Chars_Refused()
    {
        // Valid in every other way (days 7, group 12), so only the length cap refuses it.
        var value = "7;g=" + new string('0', 250) + "12";
        Assert.That(value.Length, Is.EqualTo(256));
        Assert.That(RuleActionValue.TryParse(value, out _), Is.False);
    }

    [TestCase(7, null, false, "7")]
    [TestCase(7, 12, true, "7;g=12;u=1")]
    [TestCase(3, null, true, "3;u=1")]
    [TestCase(30, 5, false, "30;g=5")]
    public void Format_RoundTrips_AndDaysOnlyIsBare(int days, int? group, bool urgent, string expected)
    {
        Assert.That(new RuleActionValue(days, group, urgent).Format(), Is.EqualTo(expected));
        Assert.That(RuleActionValue.TryParse(expected, out var r), Is.True);
        Assert.That(r.Format(), Is.EqualTo(expected));
    }
}
