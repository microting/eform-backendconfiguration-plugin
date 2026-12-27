#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

/// <summary>
/// A share link's code matches in exact case only. The Code column compares case-insensitively, so without the
/// ordinal check a code with its letters in another case found the same link. A code in the wrong case answers the
/// same empty 404 as a code that was never created; the exact code still works. Module on; today "Wed w4".
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedCalendarCodeCaseTests : SharedCalendarTestBase
{
    private readonly IUserService _admin = Substitute.For<IUserService>();

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddSingleton(_admin);
        SharedCalendarRegistrations.Add(services);
    }

    [SetUp]
    public async Task AnAdminAndAControl()
    {
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        _admin.UserId.Returns(7);
        _admin.GetCurrentUserLanguage().Returns(Task.FromResult(danish));
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var template = await TemplateAsync("Kodecase", new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        await SeedRunningControlAsync(PropertyId, template, group);
    }

    private string From => Key(Day(1, DayOfWeek.Monday));

    private string To => Key(Day(6, DayOfWeek.Sunday));

    /// <summary>A live link's code; it has a letter (43 random base64url characters without one: about 1 in 1e31).</summary>
    private async Task<string> CodeWithALetterAsync()
    {
        var code = await CreateLinkAsync();
        Assert.That(code.Any(char.IsAsciiLetter), Is.True, "a code with a letter");
        return code;
    }

    private static char OtherCase(char c)
    {
        if (char.IsAsciiLetterUpper(c)) return char.ToLowerInvariant(c);
        if (char.IsAsciiLetterLower(c)) return char.ToUpperInvariant(c);
        return c;
    }

    /// <summary>Every letter of the code in the other case.</summary>
    private static string Swapped(string code) => new(code.Select(OtherCase).ToArray());

    /// <summary>Only the first letter of the code in the other case.</summary>
    private static string OneLetterSwapped(string code)
    {
        var i = Array.FindIndex(code.ToCharArray(), char.IsAsciiLetter);
        return code[..i] + OtherCase(code[i]) + code[(i + 1)..];
    }

    private Task<SharedCalendarLink?> FindAsync(string code, DateOnly today) =>
        RequestAsync((SharedCalendarService x) => x.FindLiveLinkAsync(code, today, CancellationToken.None));

    [Test]
    public async Task Lookup_WrongCase_Null_ExactCase_Found()
    {
        var code = await CodeWithALetterAsync();
        var today = DateOnly.FromDateTime(Today);

        var exact = await FindAsync(code, today);
        var swapped = await FindAsync(Swapped(code), today);
        var oneLetter = await FindAsync(OneLetterSwapped(code), today);

        Assert.That(exact, Is.Not.Null);
        Assert.That(exact!.Code, Is.EqualTo(code));
        Assert.That(swapped, Is.Null, "every letter in the other case");
        Assert.That(oneLetter, Is.Null, "one letter in the other case");
    }

    [Test]
    public async Task Public_WrongCase_404_IdenticalToNeverCreated_ExactCase_200()
    {
        var code = await CodeWithALetterAsync();

        var exact = await GetPublicAsync(code, From, To);
        var swapped = await GetPublicAsync(Swapped(code), From, To);
        var oneLetter = await GetPublicAsync(OneLetterSwapped(code), From, To);
        var neverCreated = await GetPublicAsync(SharedCalendarService.NewCode(), From, To);

        Assert.That(exact.Status, Is.EqualTo(200), "the code exactly as handed out");
        Assert.That(neverCreated.Status, Is.EqualTo(404));
        Assert.That(neverCreated.Body, Is.Empty);
        foreach (var (wrong, because) in new[] { (swapped, "every letter"), (oneLetter, "one letter") })
        {
            Assert.That(wrong.Status, Is.EqualTo(neverCreated.Status), because);
            Assert.That(wrong.Body, Is.EqualTo(neverCreated.Body), because);
            Assert.That(wrong.Headers, Is.EquivalentTo(neverCreated.Headers), because);
        }
    }
}
