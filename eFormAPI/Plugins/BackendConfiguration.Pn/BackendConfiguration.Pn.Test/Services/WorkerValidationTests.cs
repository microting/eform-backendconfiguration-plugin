#nullable enable
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>R9: the Opret, Redigér and Ophør rules that need no database.</summary>
[TestFixture]
public class WorkerValidationTests
{
    private static WorkerSaveModel Valid() => new()
    {
        FirstName = "Mette", LastName = "Lund", PhoneNumber = "+4512345678", HireDate = new System.DateOnly(2026, 1, 1),
        PropertyIds = [1]
    };

    [Test]
    public void Save_Valid_HasNoErrors() => Assert.That(WorkerValidation.Save(Valid(), isCreate: true), Is.Empty);

    [Test]
    public void Save_Create_RequiresNamesPhoneHireDateAndAProperty() =>
        Assert.That(WorkerValidation.Save(new WorkerSaveModel { FirstName = " " }, isCreate: true), Is.EqualTo(new[]
        {
            ComplianceWorkerErrors.FirstNameRequired, ComplianceWorkerErrors.LastNameRequired,
            ComplianceWorkerErrors.PhoneRequired, ComplianceWorkerErrors.HireDateRequired,
            ComplianceWorkerErrors.PropertyRequired
        }));

    [Test]
    public void Save_Edit_DoesNotRequirePhoneOrHireDate()
    {
        var model = Valid();
        model.PhoneNumber = null;
        model.HireDate = null;
        Assert.That(WorkerValidation.Save(model, isCreate: false), Is.Empty);
    }

    [TestCase(4, true)]
    [TestCase(12, true)]
    [TestCase(6, false)]
    [TestCase(0, false)]
    public void Save_ReferencePeriod(int months, bool valid)
    {
        var model = Valid();
        model.ReferencePeriodMonths = months;
        Assert.That(WorkerValidation.Save(model, isCreate: true),
            valid ? Is.Empty : Is.EqualTo(new[] { ComplianceWorkerErrors.ReferencePeriodInvalid }));
    }

    [TestCase((short)1, null, true)]
    [TestCase((short)4, null, true)]
    [TestCase((short)5, "Flyttet", true)]
    [TestCase((short)5, null, false)]
    [TestCase((short)5, "  ", false)]
    [TestCase((short)2, "Tekst", false)]
    public void Resign_TextOnlyWithOther(short reason, string? text, bool valid) =>
        Assert.That(WorkerValidation.Resign(new WorkerResignModel
            {
                ResignedAt = new System.DateOnly(2026, 1, 1), Reason = reason, ReasonText = text
            }),
            valid ? Is.Empty : Is.EqualTo(new[] { ComplianceWorkerErrors.ResignReasonTextInvalid }));

    [Test]
    public void Resign_TextOver250_IsRefused() =>
        Assert.That(WorkerValidation.Resign(new WorkerResignModel
        {
            ResignedAt = new System.DateOnly(2026, 1, 1), Reason = 5, ReasonText = new string('a', 251)
        }), Is.EqualTo(new[] { ComplianceWorkerErrors.ResignReasonTextInvalid }));

    [TestCase((short)0)]
    [TestCase((short)6)]
    public void Resign_UnknownReason_IsRefused(short reason) =>
        Assert.That(WorkerValidation.Resign(new WorkerResignModel { Reason = reason }), Is.EqualTo(new[]
        {
            ComplianceWorkerErrors.ResignDateRequired, ComplianceWorkerErrors.ResignReasonInvalid
        }));

    [Test]
    public void Resign_NoReason_IsAllowed() =>
        Assert.That(WorkerValidation.Resign(new WorkerResignModel { ResignedAt = new System.DateOnly(2026, 1, 1) }),
            Is.Empty);

    [Test]
    public void Resign_TextWithoutReason_IsRefused() =>
        Assert.That(WorkerValidation.Resign(new WorkerResignModel
        {
            ResignedAt = new System.DateOnly(2026, 1, 1), ReasonText = "Tekst"
        }), Is.EqualTo(new[] { ComplianceWorkerErrors.ResignReasonTextInvalid }));
}
