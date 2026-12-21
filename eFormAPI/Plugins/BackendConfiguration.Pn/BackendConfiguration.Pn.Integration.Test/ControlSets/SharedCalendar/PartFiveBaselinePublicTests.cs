#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

/// <summary>
/// A tenant with the compliance module off (spec, baseline 3) on the public side: the anonymous calendar answers the
/// filter's empty 404 even for a live code, before the brake counts anything, and the link works again once the
/// module is back on.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PartFiveBaselinePublicTests : SharedCalendarTestBase
{
    private string _code = "";

    private string From => Key(Day(1, DayOfWeek.Monday));

    private string To => Key(Day(6, DayOfWeek.Sunday));

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        SharedCalendarRegistrations.Add(services);
    }

    /// <summary>A live link, made while the module is on, then the module off.</summary>
    [SetUp]
    public async Task ALiveLinkThenSwitchedOff()
    {
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var template = await TemplateAsync("Offentlig", new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        await SeedRunningControlAsync(PropertyId, template, group);
        _code = await CreateLinkAsync();
        await SwitchOffAsync();
    }

    [Test]
    public async Task Public_SwitchOff_404_EvenWithALiveCode()
    {
        var reached = false;
        BeforePublicAction = () => reached = true;

        var answer = await GetPublicAsync(_code, From, To);

        Assert.That(answer.Status, Is.EqualTo(404));
        Assert.That(answer.Body, Is.Empty);
        Assert.That(answer.Headers["Cache-Control"], Is.EqualTo("no-store"));
        Assert.That(answer.Headers.ContainsKey("Content-Language"), Is.False);
        Assert.That(reached, Is.False, "refused by the filter, before the action");
        Assert.That(await RequestAsync((SharedCalendarBrake x) => Task.FromResult(x.TrackedClients)), Is.Zero,
            "the switch runs before the brake");
    }

    [Test]
    public async Task Public_SwitchOffThenOn_LiveLinkWorksAgain()
    {
        Assert.That((await GetPublicAsync(_code, From, To)).Status, Is.EqualTo(404));

        await SwitchOnAsync();
        var answer = await GetPublicAsync(_code, From, To);

        Assert.That(answer.Status, Is.EqualTo(200));
        Assert.That(answer.Headers["Cache-Control"], Is.EqualTo("no-store"));
    }
}
