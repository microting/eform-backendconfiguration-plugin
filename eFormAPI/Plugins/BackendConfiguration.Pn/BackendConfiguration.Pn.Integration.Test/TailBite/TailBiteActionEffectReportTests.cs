using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.TailBite;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

/// <summary>Roadmap A2, "Which actions work" (owner decision D3): days from a registration with an action to the next bite in the same pen.</summary>
[TestFixture]
public class TailBiteActionEffectReportTests : TailBiteTestBase
{
    private const int ManagerSite = 7;
    private const int WorkerSite = 8;

    // The clock is 2026-10-01 07:00 UTC; twelve months back is 2025-10-01 00:00 in Copenhagen (CEST): 2025-09-30 22:00 UTC.
    private static readonly DateTime TwelveMonthsStart = new(2025, 9, 30, 22, 0, 0, DateTimeKind.Utc);
    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    private TailBiteReportsService Sut() => new(Db, NewAccess(), Clock);

    private async Task SeedManagerAsync()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(ManagerSite, manager: true);
    }

    private async Task<TailBiteActionType> ActionTypeAsync(string name, int sortOrder = 1)
    {
        var type = new TailBiteActionType { PropertyId = PropertyId, Code = name.ToUpperInvariant(), Name = name, SortOrder = sortOrder };
        await type.Create(Db);
        return type;
    }

    // A registration of the given rows that carries the given action types.
    private async Task<TailBiteRegistration> RegisterAsync(DateTime effectiveAt, TailBiteActionType[] actions,
        params (int LocationId, int Minor, int Severe)[] rows)
    {
        var (reg, _) = await SeedRegistrationAsync(effectiveAt, false, rows);
        foreach (var type in actions) await LinkAsync(reg, type);
        return reg;
    }

    private async Task<TailBiteRegistrationAction> LinkAsync(TailBiteRegistration reg, TailBiteActionType type)
    {
        var link = new TailBiteRegistrationAction { RegistrationId = reg.Id, ActionTypeId = type.Id };
        await link.Create(Db);
        return link;
    }

    // A registration with one imported row (CountUnknown: shown, never counted), carrying the given action types.
    private async Task ImportedAsync(DateTime effectiveAt, int locationId, params TailBiteActionType[] actions)
    {
        var reg = await RegisterAsync(effectiveAt, actions);
        await new TailBiteRegistrationLocation { RegistrationId = reg.Id, LocationId = locationId, MinorCount = 3, CountUnknown = true }
            .Create(Db);
    }

    private static void AssertEffect(TailBiteActionEffect effect, int used, double? medianDays, int noNewBites)
        => Assert.Multiple(() =>
        {
            Assert.That(effect.Used, Is.EqualTo(used), "used");
            Assert.That(effect.MedianDays, Is.EqualTo(medianDays), "median days");
            Assert.That(effect.NoNewBites, Is.EqualTo(noNewBites), "no new bites");
        });

    private static TailBiteActionEffect EffectOf(TailBiteActionEffectReport report, TailBiteActionType type)
        => report.Actions.Single(a => a.ActionTypeId == type.Id);

    [Test]
    public async Task MedianOfDaysToTheNextBiteInThePen_APenNeverBittenAgainCountsSeparately()
    {
        await SeedManagerAsync();
        var halm = await ActionTypeAsync("Halm");
        // Pen 309: the action, bitten again 3 days 5 hours later (floored to 3) and once more after that (not the next one).
        await RegisterAsync(Now.AddDays(-20), [halm], (Pen309Id, 2, 0));
        await RegisterAsync(Now.AddDays(-17).AddHours(5), [], (Pen309Id, 1, 0));
        await RegisterAsync(Now.AddDays(-2), [], (Pen309Id, 0, 1));
        // Pen 310: the action, an action-only registration without bites (not a bite), then bitten 5 days after the action.
        await RegisterAsync(Now.AddDays(-20), [halm], (Pen310Id, 1, 0));
        await RegisterAsync(Now.AddDays(-18), [], (Pen310Id, 0, 0));
        await RegisterAsync(Now.AddDays(-15), [], (Pen310Id, 0, 2));
        // Pen 501: the action, never bitten again; a bite in another pen is not its next bite.
        await RegisterAsync(Now.AddDays(-10), [halm], (Pen501Id, 3, 0));

        var report = await Sut().ActionEffectAsync(ManagerSite, PropertyId, 12);

        Assert.That(report.Actions.Select(a => a.ActionTypeId), Is.EqualTo(new[] { halm.Id }));
        var effect = EffectOf(report, halm);
        Assert.That((effect.Name, effect.Deleted), Is.EqualTo(("Halm", false)));
        AssertEffect(effect, used: 3, medianDays: 4, noNewBites: 1);
        Assert.That(report.From, Is.EqualTo(TwelveMonthsStart));
        Assert.That(report.From.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(report.To, Is.EqualTo(Now));
    }

    [Test]
    public async Task OnlyPensNeverBittenAgain_HaveNoMedian()
    {
        await SeedManagerAsync();
        var reb = await ActionTypeAsync("Reb");
        await RegisterAsync(Now.AddDays(-4), [reb], (Pen309Id, 1, 0));

        AssertEffect(EffectOf(await Sut().ActionEffectAsync(ManagerSite, PropertyId, 12), reb), used: 1, medianDays: null, noNewBites: 1);
    }

    [Test]
    public async Task TwoActionsOnOneRegistration_CountForBoth_MostUsedFirst_DeletedTypesByName()
    {
        await SeedManagerAsync();
        var halm = await ActionTypeAsync("Halm", 1);
        var reb = await ActionTypeAsync("Reb", 2);
        // One registration of two pens with both actions: each pen counts for each action.
        await RegisterAsync(Now.AddDays(-30), [halm, reb], (Pen309Id, 1, 0), (Pen310Id, 1, 0));
        await RegisterAsync(Now.AddDays(-28), [], (Pen309Id, 1, 0));
        await RegisterAsync(Now.AddDays(-24), [], (Pen310Id, 1, 0));
        // Halm once more, never bitten again.
        await RegisterAsync(Now.AddDays(-3), [halm], (Pen501Id, 1, 0));
        await reb.Delete(Db);

        var report = await Sut().ActionEffectAsync(ManagerSite, PropertyId, 12);

        Assert.That(report.Actions.Select(a => a.ActionTypeId), Is.EqualTo(new[] { halm.Id, reb.Id }));
        AssertEffect(EffectOf(report, halm), used: 3, medianDays: 4, noNewBites: 1);
        var rebEffect = EffectOf(report, reb);
        Assert.That((rebEffect.Name, rebEffect.Deleted), Is.EqualTo(("Reb", true)));
        AssertEffect(rebEffect, used: 2, medianDays: 4, noNewBites: 0);
    }

    [Test]
    public async Task CancelledAndImportedRows_AreIgnored_AsTheActionAndAsTheNextBite()
    {
        await SeedManagerAsync();
        var halm = await ActionTypeAsync("Halm");
        // Pen 309: the action; a cancelled bite and an imported bite in between; the counted bite 6 days after.
        await RegisterAsync(Now.AddDays(-20), [halm], (Pen309Id, 1, 0));
        await SeedRegistrationAsync(Now.AddDays(-19), true, (Pen309Id, 4, 0));
        await ImportedAsync(Now.AddDays(-18), Pen309Id);
        await RegisterAsync(Now.AddDays(-14), [], (Pen309Id, 1, 0));
        // The action on a cancelled registration, and on an imported row: neither is used.
        var (cancelledAction, _) = await SeedRegistrationAsync(Now.AddDays(-10), true, (Pen310Id, 1, 0));
        await LinkAsync(cancelledAction, halm);
        await ImportedAsync(Now.AddDays(-10), Pen501Id, halm);
        // A removed action link is not an action.
        var unlinked = await RegisterAsync(Now.AddDays(-9), [], (Pen501Id, 1, 0));
        await (await LinkAsync(unlinked, halm)).Delete(Db);

        AssertEffect(EffectOf(await Sut().ActionEffectAsync(ManagerSite, PropertyId, 12), halm), used: 1, medianDays: 6, noNewBites: 0);
    }

    [Test]
    public async Task BitesInTheSameRegistration_AreNotTheNextBite()
    {
        await SeedManagerAsync();
        var halm = await ActionTypeAsync("Halm");
        // The action's own registration has bites in the pen (two rows of it); the next bite is 2 days later.
        await RegisterAsync(Now.AddDays(-8), [halm], (Pen309Id, 2, 1), (Pen309Id, 1, 0));
        await RegisterAsync(Now.AddDays(-6), [], (Pen309Id, 1, 0));

        // Two counted rows of the pen carry the action, each 2 days from the next bite.
        AssertEffect(EffectOf(await Sut().ActionEffectAsync(ManagerSite, PropertyId, 12), halm), used: 2, medianDays: 2, noNewBites: 0);
    }

    [Test]
    public async Task Window_IsTheActionsEffectiveAt_FromCopenhagenMidnight_TheNextBiteMayBeAnyLaterOne()
    {
        await SeedManagerAsync();
        var halm = await ActionTypeAsync("Halm");
        var reb = await ActionTypeAsync("Reb");
        await RegisterAsync(TwelveMonthsStart.AddSeconds(-1), [reb], (Pen309Id, 1, 0)); // the evening before: outside
        await RegisterAsync(TwelveMonthsStart, [halm], (Pen310Id, 1, 0));               // the first instant: inside
        await RegisterAsync(Now.AddDays(-1), [], (Pen310Id, 1, 0), (Pen309Id, 1, 0));

        var twelve = await Sut().ActionEffectAsync(ManagerSite, PropertyId, 12);
        Assert.That(twelve.Actions.Select(a => a.ActionTypeId), Is.EqualTo(new[] { halm.Id }));
        Assert.That(EffectOf(twelve, halm).MedianDays, Is.EqualTo(Math.Floor((Now.AddDays(-1) - TwelveMonthsStart).TotalDays)));

        // Six months back is 2026-03-31 22:00 UTC: no action in it.
        var six = await Sut().ActionEffectAsync(ManagerSite, PropertyId, 6);
        Assert.That(six.From, Is.EqualTo(new DateTime(2026, 3, 31, 22, 0, 0, DateTimeKind.Utc)));
        Assert.That(six.Actions, Is.Empty);
    }

    [Test]
    public async Task LeavesOutOtherProperties()
    {
        await SeedManagerAsync();
        var halm = await ActionTypeAsync("Halm");
        await RegisterAsync(Now.AddDays(-5), [halm], (Pen309Id, 1, 0));
        var other = new Property { Name = "Eksempelgården I/S" };
        await other.Create(Db);
        var foreign = await RegisterAsync(Now.AddDays(-4), [halm], (Pen309Id, 1, 0));
        foreign.PropertyId = other.Id;
        await foreign.Update(Db);

        AssertEffect(EffectOf(await Sut().ActionEffectAsync(ManagerSite, PropertyId, 12), halm), used: 1, medianDays: null, noNewBites: 1);
    }

    [Test]
    public async Task RefusesAWorker_AMissingProperty_AndASwitchedOffOne_Alike()
    {
        await SeedManagerAsync();
        await SeedWorkerAsync(WorkerSite);

        await AssertRefused(() => Sut().ActionEffectAsync(WorkerSite, PropertyId, 12));
        await AssertRefused(() => Sut().ActionEffectAsync(ManagerSite, PropertyId + 1000, 12));

        var tailBite = Db.TailBiteProperties.Single(t => t.PropertyId == PropertyId);
        tailBite.Enabled = false;
        await tailBite.Update(Db);
        await AssertRefused(() => Sut().ActionEffectAsync(ManagerSite, PropertyId, 12));
    }

    [TestCase(0)]
    [TestCase(37)]
    public async Task RefusesMonthsOutside1To36(int months)
    {
        await SeedManagerAsync();
        await Assert.ThatAsync(() => Sut().ActionEffectAsync(ManagerSite, PropertyId, months), Throws.TypeOf<TailBiteValidationException>());
    }
}
