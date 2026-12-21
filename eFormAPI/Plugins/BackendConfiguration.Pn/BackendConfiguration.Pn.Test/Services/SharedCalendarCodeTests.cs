using System.Linq;
using System.Text.RegularExpressions;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class SharedCalendarCodeTests
{
    private static readonly string Good = new('a', 43);

    [Test]
    public void NewCode_Thousand_Are43Chars_MatchPattern_Distinct()
    {
        var codes = Enumerable.Range(0, 1000).Select(_ => SharedCalendarService.NewCode()).ToList();

        Assert.That(codes.All(x => x.Length == 43), Is.True);
        Assert.That(codes.All(x => Regex.IsMatch(x, @"\A[A-Za-z0-9_-]{43}\z")), Is.True);
        Assert.That(codes.All(SharedCalendarService.IsWellFormedCode), Is.True);
        Assert.That(codes.Distinct().Count(), Is.EqualTo(1000));
    }

    [Test]
    public void IsWellFormed_AcceptsAlphabetAndEdges() =>
        Assert.That(SharedCalendarService.IsWellFormedCode(Good), Is.True);

    [TestCase("")]
    [TestCase(null)]
    [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 42
    [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 44
    [TestCase("aaaaaaaaaaaaaaaaaaaaa+aaaaaaaaaaaaaaaaaaaaa")]
    [TestCase("aaaaaaaaaaaaaaaaaaaaa/aaaaaaaaaaaaaaaaaaaaa")]
    [TestCase("aaaaaaaaaaaaaaaaaaaaa=aaaaaaaaaaaaaaaaaaaaa")]
    [TestCase("aaaaaaaaaaaaaaaaaaaaa aaaaaaaaaaaaaaaaaaaaa")]
    [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n")] // 42 + newline = 43 chars
    [TestCase(" aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void IsWellFormed_Rejects(string? code) =>
        Assert.That(SharedCalendarService.IsWellFormedCode(code), Is.False);
}
