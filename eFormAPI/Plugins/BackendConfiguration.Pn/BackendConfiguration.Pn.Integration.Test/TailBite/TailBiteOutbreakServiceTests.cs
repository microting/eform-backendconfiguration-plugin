using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

[TestFixture]
public class TailBiteOutbreakServiceTests : TailBiteTestBase
{
    private static readonly FactorAnswers AllNo = new(false, false, false, false, false, false);
    private const string WrongPen = "Registreret på forkert sti";

    private TailBiteOutbreakService Sut()
    {
        var db = BackendConfigurationPnDbContext!;
        return new TailBiteOutbreakService(db, new TailBitePropertyLock(db), NewAccess(), Clock, CoreHelper(),
            new TailBiteSnapshotLoader(db), new TailBiteDecisionWriter(db));
    }

    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    private async Task<int> OpenOutbreakAsync(int? locationId = null)
    {
        var o = new TailBiteOutbreak { PropertyId = PropertyId, PropertyLocationId = locationId ?? StableAId, RuleId = RuleId,
            RuleVersion = 1, OpenedAt = Now, OpenedByRegistrationId = 1 };
        await o.Create(BackendConfigurationPnDbContext!);
        return o.Id;
    }

    // An outbreak with an assessment (Climate = yes) and one action assigned to site 8.
    private async Task<(int OutbreakId, int ActionId)> AssessedWithActionAsync(TailBiteOutbreakService sut, int? outbreakId = null)
    {
        var id = outbreakId ?? await OpenOutbreakAsync();
        await sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true },
            [new ActionInput(TailBiteFactor.Climate, "Tjek ventil 4", 8, Now.AddDays(3))]);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        return (id, (await BackendConfigurationPnDbContext.TailBiteAssessmentActions.SingleAsync()).Id);
    }

    private async Task<int> SetUpManagerWithOutbreakAsync()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true);
        return await OpenOutbreakAsync();
    }

    private async Task<TailBiteRegistration> NewRegistrationAsync(int propertyId)
    {
        var reg = new TailBiteRegistration { PropertyId = propertyId, SiteId = 7, ClientUuid = Guid.NewGuid(), RegisteredAt = Now, ReceivedAt = Now, EffectiveAt = Now };
        await reg.Create(BackendConfigurationPnDbContext!);
        return reg;
    }

    private async Task<TailBiteOutbreak> NewForeignOutbreakAsync()
    {
        // An area of another property: the outbreak's area key is a real FK.
        var area = await AddTailBiteAreaAsync(BackendConfigurationPnDbContext!, PropertyId + 1000, null, "Fremmed");
        var foreign = new TailBiteOutbreak { PropertyId = PropertyId + 1000, PropertyLocationId = area.Id, RuleId = 1, RuleVersion = 1, OpenedAt = Now, OpenedByRegistrationId = 1 };
        await foreign.Create(BackendConfigurationPnDbContext!);
        return foreign;
    }

    private async Task CloseDirectlyAsync(int outbreakId)
    {
        var o = await BackendConfigurationPnDbContext!.TailBiteOutbreaks.SingleAsync(x => x.Id == outbreakId);
        o.ClosedAt = Now;
        await o.Update(BackendConfigurationPnDbContext);
        BackendConfigurationPnDbContext.ChangeTracker.Clear();
    }

    // One registration by site 7 on Sti 309, its row linked to the outbreak.
    private async Task<TailBiteRegistration> LinkedRegistrationAsync(int outbreakId, DateTime effectiveAt, int minor, int severe)
    {
        var (reg, rowIds) = await SeedRegistrationAsync(effectiveAt, false, (Pen309Id, minor, severe));
        await new TailBiteOutbreakLink { OutbreakId = outbreakId, RegistrationLocationId = rowIds.Single() }.Create(BackendConfigurationPnDbContext!);
        return reg;
    }

    private TailBiteOutbreak ReloadOutbreak(int outbreakId)
    {
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        return BackendConfigurationPnDbContext.TailBiteOutbreaks.Single(o => o.Id == outbreakId);
    }

    [Test]
    public async Task Close_WithoutAssessment_Refused()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        await Assert.ThrowsAsync<TailBiteConflictException>(() => Sut().CloseAsync(7, id));
    }

    [Test]
    public async Task Assessment_JaWithoutAction_Rejected()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().SaveAssessmentAsync(7, id, AllNo with { Climate = true }, []));
    }

    [Test]
    public async Task Assessment_ResponsibleNotOnProperty_Rejected()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().SaveAssessmentAsync(7, id, AllNo with { Climate = true },
            [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 999, Now.AddDays(3))]));
    }

    [Test]
    public async Task Assessment_ActionOnFactorAnsweredNo_Rejected()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().SaveAssessmentAsync(7, id, AllNo,
            [new ActionInput(TailBiteFactor.Water, "Tjek vand", 7, Now.AddDays(3))]));
    }

    [Test]
    public async Task Close_WithOpenAction_Refused_AfterDoneOrWithdrawn_Allowed()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8); var id = await OpenOutbreakAsync();
        var sut = Sut();
        await sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true, Feed = true }, [
            new ActionInput(TailBiteFactor.Climate, "Tjek ventil 4", 8, Now.AddDays(3)),
            new ActionInput(TailBiteFactor.Feed, "Tjek foderautomat", 7, Now.AddDays(5))]);
        await Assert.ThrowsAsync<TailBiteConflictException>(() => sut.CloseAsync(7, id));
        var actions = await BackendConfigurationPnDbContext!.TailBiteAssessmentActions.OrderBy(a => a.Id).ToListAsync();
        await sut.SetActionDoneAsync(7, actions[0].Id, true);
        await sut.WithdrawActionAsync(7, actions[1].Id, "Ikke længere relevant");
        await sut.CloseAsync(7, id);
        BackendConfigurationPnDbContext.ChangeTracker.Clear();
        var closed = BackendConfigurationPnDbContext.TailBiteOutbreaks.Single(o => o.Id == id);
        Assert.That(closed.ClosedAt, Is.Not.Null);
        Assert.That(closed.ClosedBySiteId, Is.EqualTo(7));
    }

    [Test]
    public async Task RevisionJaToNej_WithdrawsThatFactorsActions()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var sut = Sut();
        await sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true }, [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 7, Now.AddDays(1))]);
        await sut.SaveAssessmentAsync(7, id, AllNo, []);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        Assert.That(BackendConfigurationPnDbContext.TailBiteAssessmentActions.Single().WithdrawnAt, Is.Not.Null);
        Assert.That(BackendConfigurationPnDbContext.TailBiteRiskAssessments.Single().Climate, Is.False);
    }

    [Test]
    public async Task Revision_KeepsLiveActions_AndDoesNotDuplicateAssessment()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var sut = Sut();
        await sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true }, [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 7, Now.AddDays(1))]);
        await sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true, Water = true }, [new ActionInput(TailBiteFactor.Water, "Tjek vand", 7, Now.AddDays(2))]);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        Assert.That(BackendConfigurationPnDbContext.TailBiteRiskAssessments.Count(), Is.EqualTo(1));
        Assert.That(BackendConfigurationPnDbContext.TailBiteAssessmentActions.Count(a => a.WithdrawnAt == null), Is.EqualTo(2));
    }

    [Test]
    public async Task RevisionJaToNej_KeepsDoneActionsDone()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var sut = Sut();
        var (id, actionId) = await AssessedWithActionAsync(sut);
        await sut.SetActionDoneAsync(7, actionId, true);
        await sut.SaveAssessmentAsync(7, id, AllNo, []);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        var action = BackendConfigurationPnDbContext.TailBiteAssessmentActions.Single();
        Assert.That(action.DoneAt, Is.Not.Null);
        Assert.That(action.WithdrawnAt, Is.Null);
    }

    [Test]
    public async Task Assessment_FollowUpDate_DefaultOrBeforeOpened_Rejected()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var sut = Sut();
        await Assert.ThrowsAsync<TailBiteValidationException>(() => sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true },
            [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 7, default)]));
        await Assert.ThrowsAsync<TailBiteValidationException>(() => sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true },
            [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 7, Now.AddDays(-1))]));
        await Assert.DoesNotThrowAsync(() => sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true },
            [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 7, Now)]));
    }

    [Test]
    public async Task ReanswerJaAfterWithdrawal_RequiresNewAction()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var sut = Sut();
        await sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true }, [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 7, Now.AddDays(1))]);
        await sut.SaveAssessmentAsync(7, id, AllNo, []);
        await Assert.ThrowsAsync<TailBiteValidationException>(() => sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true }, []));
        await Assert.DoesNotThrowAsync(() => sut.SaveAssessmentAsync(7, id, AllNo with { Climate = true },
            [new ActionInput(TailBiteFactor.Climate, "Tjek ventil igen", 7, Now.AddDays(2))]));
    }

    [Test]
    public async Task ConcurrentSaveAssessment_BothSucceed_OneAssessmentRow()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var (db1, db2) = (CreateFreshBackendConfigurationDbContext(), CreateFreshBackendConfigurationDbContext());
        TailBiteOutbreakService Fresh(BackendConfigurationPnDbContext db)
            => new(db, new TailBitePropertyLock(db), NewAccess(db), Clock, CoreHelper(), new TailBiteSnapshotLoader(db), new TailBiteDecisionWriter(db));
        var answers = AllNo with { Climate = true };
        await Task.WhenAll(
            Fresh(db1).SaveAssessmentAsync(7, id, answers, [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 7, Now.AddDays(1))]),
            Fresh(db2).SaveAssessmentAsync(7, id, answers, [new ActionInput(TailBiteFactor.Climate, "Tjek ventil", 7, Now.AddDays(1))]));
        Assert.That(CreateFreshBackendConfigurationDbContext().TailBiteRiskAssessments.Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task Assessment_OnClosedOutbreak_Refused()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        await CloseDirectlyAsync(id);
        await Assert.ThrowsAsync<TailBiteConflictException>(() => Sut().SaveAssessmentAsync(7, id, AllNo, []));
    }

    [Test]
    public async Task NonManager_Forbidden_EverywhereIncludingList()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7); var id = await OpenOutbreakAsync();
        var sut = Sut();
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => sut.ListAsync(7, PropertyId, true));
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => sut.GetAsync(7, id));
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => sut.CloseAsync(7, id));
    }

    [Test]
    public async Task RemovedManager_CannotAct_NewManagerCan()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8); var id = await OpenOutbreakAsync();
        var (_, actionId) = await AssessedWithActionAsync(Sut(), outbreakId: id);
        // Re-query: the service's lock cleared the change tracker, so a pre-lock instance would be detached.
        var old = BackendConfigurationPnDbContext!.PropertyWorkers.Single(p => p.WorkerId == 7 && p.PropertyId == PropertyId);
        await old.Delete(BackendConfigurationPnDbContext);
        var newManager = BackendConfigurationPnDbContext!.PropertyWorkers.Single(p => p.WorkerId == 8 && p.PropertyId == PropertyId);
        newManager.TailBiteManager = true; await newManager.Update(BackendConfigurationPnDbContext);
        var sut = Sut();
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => sut.SaveAssessmentAsync(7, id, AllNo, []));
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => sut.SetActionDoneAsync(7, actionId, true));
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => sut.CloseAsync(7, id));
        await Assert.DoesNotThrowAsync(() => sut.SaveAssessmentAsync(8, id, AllNo, []));
    }

    [Test]
    public async Task CancelRegistration_SetsCancelled_DoesNotCloseOutbreak()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var reg = await NewRegistrationAsync(PropertyId);
        await Sut().CancelRegistrationAsync(7, reg.Id, "Registreret på forkert sti");
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        var cancelled = BackendConfigurationPnDbContext.TailBiteRegistrations.Single(r => r.Id == reg.Id);
        Assert.That(cancelled.CancelledAt, Is.Not.Null);
        Assert.That(cancelled.CancelledBySiteId, Is.EqualTo(7));
        Assert.That(cancelled.CancelReason, Is.EqualTo("Registreret på forkert sti"));
        Assert.That(BackendConfigurationPnDbContext.TailBiteOutbreaks.Single(o => o.Id == id).ClosedAt, Is.Null);
    }

    [Test]
    public async Task CancelRegistration_IsIdempotent_AndNeedsReason()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true);
        var reg = await NewRegistrationAsync(PropertyId);
        var sut = Sut();
        await Assert.ThrowsAsync<TailBiteValidationException>(() => sut.CancelRegistrationAsync(7, reg.Id, "  "));
        await sut.CancelRegistrationAsync(7, reg.Id, "Første årsag");
        await sut.CancelRegistrationAsync(7, reg.Id, "Anden årsag");
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        Assert.That(BackendConfigurationPnDbContext.TailBiteRegistrations.Single(r => r.Id == reg.Id).CancelReason, Is.EqualTo("Første årsag"));
    }

    [Test]
    public async Task CancelRegistration_OtherPropertysRegistration_Forbidden()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true);
        var reg = await NewRegistrationAsync(PropertyId + 1000);
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => Sut().CancelRegistrationAsync(7, reg.Id, "Forkert"));
    }

    // ---------- cancelling re-evaluates the open outbreaks behind the registration (default rule: 5 bitten or 1 severe in 7 days) ----------

    [Test]
    public async Task CancelRegistration_OnlyRegistrationBehindOutbreak_ClosesItByTheCanceller()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var reg = await LinkedRegistrationAsync(id, Now, 3, 1);
        Clock.Advance(TimeSpan.FromHours(2));
        await Sut().CancelRegistrationAsync(7, reg.Id, WrongPen);
        var o = ReloadOutbreak(id);
        Assert.That(o.ClosedAt, Is.EqualTo(Now));
        Assert.That(o.ClosedBySiteId, Is.EqualTo(7));
        // The closing moment is the cancel's own, so the closure is traceable to that cancelled registration and its reason.
        Assert.That(BackendConfigurationPnDbContext!.TailBiteRegistrations.Single(r => r.Id == reg.Id).CancelledAt, Is.EqualTo(o.ClosedAt));
    }

    [Test]
    public async Task CancelRegistration_RestStillMeetTheRule_OutbreakStaysOpen()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var cancelled = await LinkedRegistrationAsync(id, Now, 2, 0);
        await LinkedRegistrationAsync(id, Now, 1, 1); // 1 severe on its own still fires the rule
        await Sut().CancelRegistrationAsync(7, cancelled.Id, WrongPen);
        var o = ReloadOutbreak(id);
        Assert.That(o.ClosedAt, Is.Null);
        Assert.That(o.ClosedBySiteId, Is.Null);
    }

    [Test]
    public async Task CancelRegistration_RestNoLongerMeetTheRule_ClosesEvenWithOpenFollowUp()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var sut = Sut();
        var (id, _) = await AssessedWithActionAsync(sut); // an open follow-up does not hold the outbreak open
        var cancelled = await LinkedRegistrationAsync(id, Now, 2, 1);
        await LinkedRegistrationAsync(id, Now, 3, 0); // 3 bitten, 0 severe: below the rule
        await sut.CancelRegistrationAsync(7, cancelled.Id, WrongPen);
        var o = ReloadOutbreak(id);
        Assert.That(o.ClosedAt, Is.EqualTo(Now));
        Assert.That(o.ClosedBySiteId, Is.EqualTo(7));
    }

    [Test]
    public async Task CancelRegistration_RestMeetTheThresholdOnlyOverMoreThanTheWindow_Closes()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var cancelled = await LinkedRegistrationAsync(id, Now, 0, 1);
        await LinkedRegistrationAsync(id, Now.AddDays(-8), 3, 0);
        await LinkedRegistrationAsync(id, Now, 3, 0); // 6 bitten in all, but never 5 within 7 days
        await Sut().CancelRegistrationAsync(7, cancelled.Id, WrongPen);
        Assert.That(ReloadOutbreak(id).ClosedAt, Is.EqualTo(Now));
    }

    [Test]
    public async Task CancelRegistration_UsesTheRuleVersionThatOpenedTheOutbreak()
    {
        var id = await SetUpManagerWithOutbreakAsync(); // opened by rule version 1: 5 bitten or 1 severe
        var cancelled = await LinkedRegistrationAsync(id, Now, 0, 1);
        await LinkedRegistrationAsync(id, Now, 3, 0);
        var rule = await BackendConfigurationPnDbContext!.TailBiteRules.SingleAsync(r => r.Id == RuleId);
        rule.MinBittenPigs = 2; // version 2 would still fire on the 3 bitten left
        await rule.Update(BackendConfigurationPnDbContext);
        await Sut().CancelRegistrationAsync(7, cancelled.Id, WrongPen);
        Assert.That(ReloadOutbreak(id).ClosedAt, Is.EqualTo(Now));
    }

    [Test]
    public async Task CancelRegistration_RowsInTwoOutbreaks_ClosesBoth()
    {
        var inStableA = await SetUpManagerWithOutbreakAsync();
        var inStableB = await OpenOutbreakAsync(StableBId);
        var (reg, rowIds) = await SeedRegistrationAsync(Now, false, (Pen309Id, 3, 1), (Pen501Id, 0, 1));
        await new TailBiteOutbreakLink { OutbreakId = inStableA, RegistrationLocationId = rowIds[0] }.Create(BackendConfigurationPnDbContext!);
        await new TailBiteOutbreakLink { OutbreakId = inStableB, RegistrationLocationId = rowIds[1] }.Create(BackendConfigurationPnDbContext!);
        await Sut().CancelRegistrationAsync(7, reg.Id, WrongPen);
        Assert.That(ReloadOutbreak(inStableA).ClosedAt, Is.EqualTo(Now));
        Assert.That(ReloadOutbreak(inStableB).ClosedAt, Is.EqualTo(Now));
    }

    [Test]
    public async Task CancelRegistration_AlreadyClosedOutbreak_IsUntouched()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var reg = await LinkedRegistrationAsync(id, Now, 3, 1);
        await CloseDirectlyAsync(id);
        var closedAt = ReloadOutbreak(id).ClosedAt;
        Clock.Advance(TimeSpan.FromHours(2));
        await Sut().CancelRegistrationAsync(7, reg.Id, WrongPen);
        var o = ReloadOutbreak(id);
        Assert.That(o.ClosedAt, Is.EqualTo(closedAt));
        Assert.That(o.ClosedBySiteId, Is.Null);
    }

    [Test]
    public async Task CancelRegistration_SecondCancel_LeavesTheClosureAsItWas()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var reg = await LinkedRegistrationAsync(id, Now, 3, 1);
        var sut = Sut();
        await sut.CancelRegistrationAsync(7, reg.Id, "Første årsag");
        var closedAt = ReloadOutbreak(id).ClosedAt;
        Assert.That(closedAt, Is.Not.Null); // the first cancel closed it
        Clock.Advance(TimeSpan.FromHours(2));
        await sut.CancelRegistrationAsync(7, reg.Id, "Anden årsag");
        var o = ReloadOutbreak(id);
        Assert.That(o.ClosedAt, Is.EqualTo(closedAt));
        Assert.That(o.ClosedBySiteId, Is.EqualTo(7));
    }

    [Test]
    public async Task OtherPropertysOutbreak_Forbidden()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true);
        var foreign = await NewForeignOutbreakAsync();
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => Sut().GetAsync(7, foreign.Id));
    }

    [Test]
    public async Task GetForAction_ReturnsOwningOutbreak_NonManagerForbidden_UnknownNotFound()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var sut = Sut();
        var (outbreakId, actionId) = await AssessedWithActionAsync(sut);
        var detail = await sut.GetForActionAsync(7, actionId);
        Assert.That(detail.Summary.Id, Is.EqualTo(outbreakId));
        Assert.That(detail.Actions.Single().Id, Is.EqualTo(actionId));
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => sut.GetForActionAsync(8, actionId));
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => sut.GetForActionAsync(7, actionId + 999));
    }

    [Test]
    public async Task MissingIds_RefusedLikeForeignIds()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var sut = Sut();
        var foreign = await NewForeignOutbreakAsync();
        var foreignAssessment = new TailBiteRiskAssessment { OutbreakId = foreign.Id, Climate = true, AssessedBySiteId = 9, AssessedAt = Now };
        await foreignAssessment.Create(BackendConfigurationPnDbContext!);
        var foreignAction = new TailBiteAssessmentAction { AssessmentId = foreignAssessment.Id, Factor = TailBiteFactor.Climate,
            Description = "Tjek ventil 4", ResponsibleSiteId = 9, FollowUpDate = Now.AddDays(3) };
        await foreignAction.Create(BackendConfigurationPnDbContext!);
        var foreignRegistration = await NewRegistrationAsync(PropertyId + 1000);
        const int missing = int.MaxValue;

        await AssertRefusedAlike(() => sut.GetAsync(7, missing), () => sut.GetAsync(7, foreign.Id));
        await AssertRefusedAlike(() => sut.SaveAssessmentAsync(7, missing, AllNo, []), () => sut.SaveAssessmentAsync(7, foreign.Id, AllNo, []));
        await AssertRefusedAlike(() => sut.CloseAsync(7, missing), () => sut.CloseAsync(7, foreign.Id));
        await AssertRefusedAlike(() => sut.GetForActionAsync(7, missing), () => sut.GetForActionAsync(7, foreignAction.Id));
        await AssertRefusedAlike(() => sut.SetActionDoneAsync(7, missing, true), () => sut.SetActionDoneAsync(7, foreignAction.Id, true));
        await AssertRefusedAlike(() => sut.WithdrawActionAsync(7, missing, "Dublet"), () => sut.WithdrawActionAsync(7, foreignAction.Id, "Dublet"));
        await AssertRefusedAlike(() => sut.ReassignActionAsync(7, missing, 8), () => sut.ReassignActionAsync(7, foreignAction.Id, 8));
        await AssertRefusedAlike(() => sut.CancelRegistrationAsync(7, missing, "Forkert"),
            () => sut.CancelRegistrationAsync(7, foreignRegistration.Id, "Forkert"));
        // A plain worker on the property gets the same refusal for an id that does exist there.
        var own = await OpenOutbreakAsync();
        await AssertRefusedAlike(() => sut.GetAsync(8, missing), () => sut.GetAsync(8, own));
    }

    [Test]
    public async Task Done_SetsAndClears()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var sut = Sut();
        var (_, actionId) = await AssessedWithActionAsync(sut);
        await sut.SetActionDoneAsync(7, actionId, true);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        var done = BackendConfigurationPnDbContext.TailBiteAssessmentActions.Single();
        Assert.That(done.DoneAt, Is.Not.Null);
        Assert.That(done.DoneBySiteId, Is.EqualTo(7));
        await sut.SetActionDoneAsync(7, actionId, false);
        BackendConfigurationPnDbContext.ChangeTracker.Clear();
        var undone = BackendConfigurationPnDbContext.TailBiteAssessmentActions.Single();
        Assert.That(undone.DoneAt, Is.Null);
        Assert.That(undone.DoneBySiteId, Is.Null);
    }

    [Test]
    public async Task Withdraw_RequiresReason_AndRecordsIt()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var sut = Sut();
        var (_, actionId) = await AssessedWithActionAsync(sut);
        await Assert.ThrowsAsync<TailBiteValidationException>(() => sut.WithdrawActionAsync(7, actionId, " "));
        await sut.WithdrawActionAsync(7, actionId, "Droppet");
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        var a = BackendConfigurationPnDbContext.TailBiteAssessmentActions.Single();
        Assert.That(a.WithdrawnAt, Is.Not.Null);
        Assert.That(a.WithdrawnReason, Is.EqualTo("Droppet"));
    }

    [Test]
    public async Task Reassign_ValidatesWorkerOnProperty()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8); await SeedWorkerAsync(9);
        var sut = Sut();
        var (_, actionId) = await AssessedWithActionAsync(sut);
        await Assert.ThrowsAsync<TailBiteValidationException>(() => sut.ReassignActionAsync(7, actionId, 999));
        await sut.ReassignActionAsync(7, actionId, 9);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        Assert.That(BackendConfigurationPnDbContext.TailBiteAssessmentActions.Single().ResponsibleSiteId, Is.EqualTo(9));
    }

    [Test]
    public async Task ActionChanges_OnClosedOutbreak_Refused()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var sut = Sut();
        var (outbreakId, actionId) = await AssessedWithActionAsync(sut);
        await sut.SetActionDoneAsync(7, actionId, true);
        await sut.CloseAsync(7, outbreakId);
        await Assert.ThrowsAsync<TailBiteConflictException>(() => sut.SetActionDoneAsync(7, actionId, false));
        await Assert.ThrowsAsync<TailBiteConflictException>(() => sut.WithdrawActionAsync(7, actionId, "Sent"));
        await Assert.ThrowsAsync<TailBiteConflictException>(() => sut.ReassignActionAsync(7, actionId, 8));
    }

    [Test]
    public async Task Action_OfOtherPropertysOutbreak_Forbidden()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true);
        var foreign = await NewForeignOutbreakAsync();
        var assessment = new TailBiteRiskAssessment { OutbreakId = foreign.Id, AssessedBySiteId = 1, AssessedAt = Now };
        await assessment.Create(BackendConfigurationPnDbContext);
        var action = new TailBiteAssessmentAction { AssessmentId = assessment.Id, Factor = TailBiteFactor.Water, Description = "x", ResponsibleSiteId = 1, FollowUpDate = Now };
        await action.Create(BackendConfigurationPnDbContext);
        await Assert.ThrowsAsync<TailBiteForbiddenException>(() => Sut().SetActionDoneAsync(7, action.Id, true));
    }

    [Test]
    public async Task ListAndGet_ReportSummaryAnswersActionsAndRegistrations()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var sut = Sut();
        var (reg, rowIds) = await SeedRegistrationAsync(Now, false, (Pen309Id, 3, 1));
        var (outbreakId, _) = await AssessedWithActionAsync(sut);
        await new TailBiteOutbreakLink { OutbreakId = outbreakId, RegistrationLocationId = rowIds[0] }.Create(BackendConfigurationPnDbContext!);
        var other = await OpenOutbreakAsync(StableBId); // a different location: at most one open outbreak per location
        await CloseDirectlyAsync(other);

        var open = await sut.ListAsync(7, PropertyId, openOnly: true);
        Assert.That(open.Select(o => o.Id), Is.EqualTo(new[] { outbreakId }));
        Assert.That(open[0].Assessed, Is.True);
        Assert.That(open[0].OpenActions, Is.EqualTo(1));
        Assert.That((await sut.ListAsync(7, PropertyId, openOnly: false)).Count, Is.EqualTo(2));

        var detail = await sut.GetAsync(7, outbreakId);
        Assert.That(detail.RuleId, Is.EqualTo(RuleId));
        Assert.That(detail.RegistrationIds, Is.EqualTo(new[] { reg.Id }));
        Assert.That(detail.Answers!.Climate, Is.True);
        Assert.That(detail.Actions.Single().Description, Is.EqualTo("Tjek ventil 4"));
    }

    [Test]
    public async Task OpenCount_CountsOpenOutbreaks_AndThoseWithoutAnAssessment()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true);
        var sut = Sut();
        await OpenOutbreakAsync(StableAId); // open, not assessed
        var assessed = await OpenOutbreakAsync(StableBId);
        await sut.SaveAssessmentAsync(7, assessed, AllNo, []); // open, assessed
        var withRemovedAssessment = await OpenOutbreakAsync(SectionId);
        var dropped = new TailBiteRiskAssessment { OutbreakId = withRemovedAssessment, AssessedBySiteId = 7, AssessedAt = Now };
        await dropped.Create(BackendConfigurationPnDbContext!);
        await dropped.Delete(BackendConfigurationPnDbContext!); // open, its only assessment removed: not assessed
        await CloseDirectlyAsync(await OpenOutbreakAsync(Pen310Id)); // closed
        var cancelledAway = await OpenOutbreakAsync(Pen501Id);
        var reg = await LinkedRegistrationAsync(cancelledAway, Now, 3, 1);
        await sut.CancelRegistrationAsync(7, reg.Id, WrongPen); // closed by cancelling its only registration
        Assert.That(ReloadOutbreak(cancelledAway).ClosedAt, Is.Not.Null); // precondition
        var removed = ReloadOutbreak(await OpenOutbreakAsync(RootId));
        await removed.Delete(BackendConfigurationPnDbContext!); // removed
        var (otherPropertyId, _) = await SeedOtherManagedPropertyWithOutbreakAsync(7); // another property's open outbreak

        Assert.That(await sut.OpenCountAsync(7, PropertyId), Is.EqualTo(new OpenOutbreakCount(3, 2)));
        Assert.That(await sut.OpenCountAsync(7, otherPropertyId), Is.EqualTo(new OpenOutbreakCount(1, 1)));
    }

    [Test]
    public async Task OpenCount_NoOutbreaks_IsZero()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true);
        Assert.That(await Sut().OpenCountAsync(7, PropertyId), Is.EqualTo(new OpenOutbreakCount(0, 0)));
    }

    [Test]
    public async Task OpenCount_NonManagerForeignAndMissingProperty_RefusedAlike()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7); await OpenOutbreakAsync(); await NewForeignOutbreakAsync();
        var sut = Sut();
        await AssertRefused(() => sut.OpenCountAsync(7, PropertyId));
        await AssertRefusedAlike(
            () => sut.OpenCountAsync(7, int.MaxValue),
            () => sut.OpenCountAsync(7, PropertyId + 1000));
    }

    [Test]
    public async Task ListAndGet_SumBittenAndSeverePigs_OverNonCancelledLinkedRows()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var (_, live) = await SeedRegistrationAsync(Now, false, (Pen309Id, 2, 1), (Pen310Id, 3, 0));
        var (_, cancelled) = await SeedRegistrationAsync(Now, true, (Pen309Id, 4, 4));
        await SeedRegistrationAsync(Now, false, (Pen501Id, 9, 9)); // not linked: never counted
        foreach (var rowId in live.Concat(cancelled))
            await new TailBiteOutbreakLink { OutbreakId = id, RegistrationLocationId = rowId }.Create(BackendConfigurationPnDbContext!);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();

        var summary = (await Sut().ListAsync(7, PropertyId, openOnly: true)).Single();
        Assert.That((summary.BittenPigs, summary.SeverePigs), Is.EqualTo((6, 1)));
        var detail = await Sut().GetAsync(7, id);
        Assert.That((detail.Summary.BittenPigs, detail.Summary.SeverePigs), Is.EqualTo((6, 1)));
    }

    // D4: imported old rows (CountUnknown) are never counted; neither are cancelled or removed registrations and removed rows.
    [Test]
    public async Task ListAndGet_PigCounts_LeaveOutImportedCancelledAndRemovedRows()
    {
        var id = await SetUpManagerWithOutbreakAsync();
        var (_, liveRows) = await SeedRegistrationAsync(Now, false, (Pen309Id, 2, 1), (Pen310Id, 3, 0));
        // (RegistrationId, LocationId) is unique: the imported row needs its own registration.
        var (importedReg, _) = await SeedRegistrationAsync(Now, false);
        var imported = new TailBiteRegistrationLocation { RegistrationId = importedReg.Id, PropertyLocationId = Pen309Id,
            MinorCount = 4, SevereCount = 2, CountUnknown = true };
        await imported.Create(Db);
        var (_, cancelledRows) = await SeedRegistrationAsync(Now, true, (Pen309Id, 5, 5));
        var (removedReg, removedRegRows) = await SeedRegistrationAsync(Now, false, (Pen309Id, 7, 7));
        await removedReg.Delete(Db); // registration removed: its rows never count
        var (_, removedRows) = await SeedRegistrationAsync(Now, false, (Pen309Id, 8, 8));
        var removedRow = await Db.TailBiteRegistrationLocations.SingleAsync(r => r.Id == removedRows[0]);
        await removedRow.Delete(Db); // row removed: never counts
        var linked = liveRows.Append(imported.Id).Concat(cancelledRows).Concat(removedRegRows).Concat(removedRows);
        foreach (var rowId in linked)
            await new TailBiteOutbreakLink { OutbreakId = id, RegistrationLocationId = rowId }.Create(Db);
        Db.ChangeTracker.Clear();

        var summary = (await Sut().ListAsync(7, PropertyId, openOnly: true)).Single();
        Assert.That((summary.BittenPigs, summary.SeverePigs), Is.EqualTo((6, 1)));
        var detail = await Sut().GetAsync(7, id);
        Assert.That((detail.Summary.BittenPigs, detail.Summary.SeverePigs), Is.EqualTo((6, 1)));
    }

    [Test]
    public async Task ListWorkerSiteIds_ManagerGetsTheActiveWorkersOfTheProperty()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true); await SeedWorkerAsync(8);
        var left = await SeedWorkerAsync(9);
        await left.Delete(BackendConfigurationPnDbContext!);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        Assert.That(await Sut().ListWorkerSiteIdsAsync(7, PropertyId), Is.EqualTo(new[] { 7, 8 }));
    }

    [Test]
    public async Task ListWorkerSiteIds_ResignedWorkerIsNotListed()
    {
        var core = await GetCore();
        var sdk = core.DbContextHelper.GetDbContext();
        var active = await SeedSdkSiteWithWorkerAsync(sdk, resigned: false);
        var gone = await SeedSdkSiteWithWorkerAsync(sdk, resigned: true);
        await SeedTreeAsync(); await SeedWorkerAsync(7, manager: true);
        await SeedWorkerAsync(active); await SeedWorkerAsync(gone);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        Assert.That(await Sut().ListWorkerSiteIdsAsync(7, PropertyId), Is.EqualTo(new[] { 7, active }.OrderBy(i => i)));
    }

    [Test]
    public async Task ListWorkerSiteIds_NonManagerAndForeignProperty_RefusedAlike()
    {
        await SeedTreeAsync(); await SeedWorkerAsync(7);
        await AssertRefusedAlike(
            () => Sut().ListWorkerSiteIdsAsync(7, PropertyId),
            () => Sut().ListWorkerSiteIdsAsync(7, PropertyId + 1000));
    }

    // #1477: a paused property's outbreaks are refused like a foreign id; the manager's other property keeps working.
    [Test]
    public async Task PausedProperty_OutbreakPathsRefused_OtherPropertyWorks_ReEnableRestores()
    {
        var sut = Sut();
        var pausedId = await SetUpManagerWithOutbreakAsync();
        await SeedWorkerAsync(8);
        var (_, actionId) = await AssessedWithActionAsync(sut, pausedId);
        var registration = await NewRegistrationAsync(PropertyId);

        var (otherPropertyId, otherOutbreakId) = await SeedOtherManagedPropertyWithOutbreakAsync(7);

        await SetEnabledAsync(false);

        await AssertRefused(() => sut.GetAsync(7, pausedId));
        await AssertRefused(() => sut.GetForActionAsync(7, actionId));
        await AssertRefused(() => sut.ListAsync(7, PropertyId, openOnly: true));
        await AssertRefused(() => sut.OpenCountAsync(7, PropertyId));
        await AssertRefused(() => sut.ListWorkerSitesAsync(7, PropertyId));
        await AssertRefused(() => sut.SaveAssessmentAsync(7, pausedId, AllNo with { Climate = true }, []));
        await AssertRefused(() => sut.SetActionDoneAsync(7, actionId, true));
        await AssertRefused(() => sut.SetActionDoneAsync(7, actionId, false));
        await AssertRefused(() => sut.WithdrawActionAsync(7, actionId, "Dublet"));
        await AssertRefused(() => sut.ReassignActionAsync(7, actionId, 7));
        await AssertRefused(() => sut.CloseAsync(7, pausedId));
        await AssertRefused(() => sut.CancelRegistrationAsync(7, registration.Id, "Forkert"));
        Assert.That((await sut.GetAsync(7, otherOutbreakId)).Summary.Id, Is.EqualTo(otherOutbreakId));
        Assert.That(await sut.ListAsync(7, otherPropertyId, openOnly: true), Has.Count.EqualTo(1));
        Assert.That((await sut.OpenCountAsync(7, otherPropertyId)).Open, Is.EqualTo(1));

        await SetEnabledAsync(true);

        Assert.That((await sut.GetAsync(7, pausedId)).Summary.Id, Is.EqualTo(pausedId));
        await sut.SetActionDoneAsync(7, actionId, true);
    }

    // A second enabled property with a root, its default rule and one open outbreak, managed by `managerSiteId`.
    private async Task<(int PropertyId, int OutbreakId)> SeedOtherManagedPropertyWithOutbreakAsync(int managerSiteId)
    {
        var db = BackendConfigurationPnDbContext!;
        var other = new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property { Name = "Ejendom Anden" };
        await other.Create(db);
        await new TailBiteProperty { PropertyId = other.Id, Enabled = true, EnabledAt = Now }.Create(db);
        var root = await AddTailBiteAreaAsync(db, other.Id, null, "Ejendom Anden");
        var rule = TailBiteDefaults.DefaultRule(root.Id);
        await rule.Create(db);
        var outbreak = new TailBiteOutbreak { PropertyId = other.Id, PropertyLocationId = root.Id, RuleId = rule.Id,
            RuleVersion = 1, OpenedAt = Now, OpenedByRegistrationId = 1 };
        await outbreak.Create(db);
        await new PropertyWorker { PropertyId = other.Id, WorkerId = managerSiteId, TailBiteManager = true }.Create(db);
        return (other.Id, outbreak.Id);
    }

    private async Task SetEnabledAsync(bool enabled)
    {
        var db = BackendConfigurationPnDbContext!;
        var prop = await db.TailBiteProperties.SingleAsync(p => p.PropertyId == PropertyId);
        prop.Enabled = enabled;
        await prop.Update(db);
        db.ChangeTracker.Clear();
    }
}
