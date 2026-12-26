#nullable enable
using System.Linq;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceWorkerGroups;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>R11: group names (trim, required, length, equal ignoring case), the Ansvarsområde, the standard groups.</summary>
[TestFixture]
public class WorkerGroupNamesTests
{
    [Test]
    public void Standard_IsTheEightNamesInSkallensOrder() =>
        Assert.That(WorkerGroupNames.Standard, Is.EqualTo(new[]
        {
            "Teknik og vedligehold", "Foder", "Vask og hygiejne", "Sundhed og medicin", "Levering og logistik", "Gylle",
            "Kontor", "Mark"
        }));

    [TestCase("Foder", "foder", true)]
    [TestCase(" Foder ", "FODER", true)]
    [TestCase("Miljøteam", "MILJØTEAM", true)]
    [TestCase("Foder", "Foder 2", false)]
    [TestCase(null, "", true)]
    public void Same(string? a, string? b, bool expected) =>
        Assert.That(WorkerGroupNames.Same(a, b), Is.EqualTo(expected));

    [TestCase("Foder", new string[0])]
    [TestCase("   ", new[] { ComplianceWorkerGroupErrors.NameRequired })]
    [TestCase(null, new[] { ComplianceWorkerGroupErrors.NameRequired })]
    public void Validate(string? name, string[] expected) =>
        Assert.That(WorkerGroupNames.Validate(name), Is.EqualTo(expected));

    [Test]
    public void Validate_RefusesMoreThan255Chars()
    {
        Assert.That(WorkerGroupNames.Validate(new string('a', 255)), Is.Empty);
        Assert.That(WorkerGroupNames.Validate(new string('a', 256)),
            Is.EqualTo(new[] { ComplianceWorkerGroupErrors.NameTooLong }));
    }

    [Test]
    public void Description_IsTrimmed_EmptyIsNull_TooLongIsRefused()
    {
        Assert.That(WorkerGroupNames.Description("  Fodring  "), Is.EqualTo("Fodring"));
        Assert.That(WorkerGroupNames.Description("   "), Is.Null);
        Assert.That(WorkerGroupNames.Description(null), Is.Null);
        var e = Assert.Throws<ComplianceRequestException>(() => WorkerGroupNames.Description(new string('a', 501)));
        Assert.That(e!.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerGroupErrors.DescriptionTooLong }));
    }

    [Test]
    public void Preview_MarksExistingNamesIgnoringCaseAndSpaces()
    {
        var preview = WorkerGroupNames.Preview([" foder", "GYLLE ", "Staldfolk"]);

        Assert.That(preview.Where(x => x.Exists).Select(x => x.Name), Is.EqualTo(new[] { "Foder", "Gylle" }));
        Assert.That(preview.Select(x => x.Name), Is.EqualTo(WorkerGroupNames.Standard));
    }
}
