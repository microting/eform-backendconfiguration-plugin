#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.ComplianceWorkers.Import;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// N6 follow-up (R12): the dry run marks a row whose full name Opret would refuse ("TheEmployeeAlreadyExist"): a live
/// worker of that name, or a row above it in the file. Only rows that would be created count.
/// </summary>
[TestFixture]
public class WorkerImportNameRulesTests
{
    private static WorkerImportLookup Lookup(IEnumerable<string>? siteNames = null, IEnumerable<string>? phones = null) => new()
    {
        Roles = [(5, "employee", "Medarbejder")],
        DefaultRoleId = 5,
        Groups = [(10, "Foder")],
        Properties = [(100, "Bakkevej 14")],
        LanguageCodes = ["da"],
        Phones = (phones ?? []).ToHashSet(),
        EmployeeNos = new HashSet<string>(),
        SiteNames = new HashSet<string>(siteNames ?? [], StringComparer.OrdinalIgnoreCase)
    };

    private static WorkerImportFileRow Row(int number, string first, string last, string phone, string employeeNo = "") =>
        new(number, new Dictionary<WorkerImportColumn, string>
        {
            [WorkerImportColumn.FirstName] = first, [WorkerImportColumn.LastName] = last,
            [WorkerImportColumn.Phone] = phone, [WorkerImportColumn.HireDate] = "01-03-2026",
            [WorkerImportColumn.Properties] = "Bakkevej 14", [WorkerImportColumn.Groups] = "Foder",
            [WorkerImportColumn.Role] = "", [WorkerImportColumn.Language] = "", [WorkerImportColumn.Email] = "",
            [WorkerImportColumn.EmployeeNo] = employeeNo, [WorkerImportColumn.TimeRegistration] = "",
            [WorkerImportColumn.ReferencePeriod] = ""
        });

    private static string[] Codes(WorkerImportCheckedRow row) => row.Issues.Select(x => x.Code).ToArray();

    [Test]
    public void ANameOfALiveWorker_IsAnError_IgnoringCaseAndSpaces()
    {
        var row = WorkerImportRules.Check([Row(2, " mette ", "LUND", "20112233")], Lookup(["Mette Lund"])).Single();

        Assert.Multiple(() =>
        {
            Assert.That(row.Status, Is.EqualTo(WorkerImportStatuses.Error));
            Assert.That(Codes(row), Is.EqualTo(new[] { WorkerImportIssueCodes.NameInUse }));
            Assert.That(row.Issues.Single().IsError, Is.True);
        });
    }

    [Test]
    public void TheSameNameTwiceInTheFile_MarksTheSecondRow()
    {
        var rows = WorkerImportRules.Check(
            [Row(2, "Mette", "Lund", "20112233"), Row(3, "Mette", "lund", "20112244")], Lookup());

        Assert.Multiple(() =>
        {
            Assert.That(rows[0].Status, Is.EqualTo(WorkerImportStatuses.Ok), string.Join(",", Codes(rows[0])));
            Assert.That(rows[1].Status, Is.EqualTo(WorkerImportStatuses.Error));
            Assert.That(Codes(rows[1]), Is.EqualTo(new[] { WorkerImportIssueCodes.NameTwiceInFile }));
        });
    }

    [Test]
    public void ARowThatIsSkippedOrAlreadyAnError_NeitherClashesNorBlocksALaterRow()
    {
        var rows = WorkerImportRules.Check(
        [
            Row(2, "Mette", "Lund", "20112233"), // its mobile is known: "Findes allerede", skipped
            Row(3, "Mette", "Lund", "notaphone"), // already an error for its mobile
            Row(4, "Mette", "Lund", "20112255")
        ], Lookup(siteNames: ["Mette Lund Hansen"], phones: ["+4520112233"]));

        Assert.Multiple(() =>
        {
            Assert.That(rows[0].Status, Is.EqualTo(WorkerImportStatuses.Exists));
            Assert.That(Codes(rows[1]), Does.Not.Contain(WorkerImportIssueCodes.NameTwiceInFile));
            Assert.That(rows[2].Status, Is.EqualTo(WorkerImportStatuses.Ok), string.Join(",", Codes(rows[2])));
        });
    }

    [Test]
    public void FullName_IsTrimmed_AndNullWhenAPartIsMissing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WorkerImportRules.FullName(new() { FirstName = " Mette ", LastName = "Lund " }), Is.EqualTo("Mette Lund"));
            Assert.That(WorkerImportRules.FullName(new() { FirstName = "Mette", LastName = " " }), Is.Null);
        });
    }
}
