#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceWorkers.Import;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// N6 "Importér medarbejdere": the row check. Opret's own rules give Opret's keys; the file adds formats, names that
/// match nothing and numbers twice in the file. A missing group is a warning (M8); a known mobile is "Findes allerede".
/// </summary>
[TestFixture]
public class WorkerImportRulesTests
{
    private static WorkerImportLookup Lookup(IEnumerable<string>? phones = null, IEnumerable<string>? employeeNos = null) => new()
    {
        Roles = [(1, "owner", "Ejer"), (5, "employee", "Medarbejder"), (6, "apprentice", "Elev/medhjælper")],
        DefaultRoleId = 5,
        Groups = [(10, "Foder"), (11, "Miljøteam")],
        Properties = [(100, "Bakkevej 14"), (101, "Søvej 2"), (102, "Dobbelt"), (103, "dobbelt")],
        LanguageCodes = ["da", "en-US", "uk-UA", "de-DE"],
        Phones = (phones ?? []).ToHashSet(),
        EmployeeNos = (employeeNos ?? []).ToHashSet()
    };

    private static WorkerImportFileRow Row(int number = 2, string first = "Mette", string last = "Lund",
        string phone = "20112233", string hire = "01-03-2026", string properties = "Bakkevej 14",
        string groups = "Foder", string role = "", string language = "", string email = "", string employeeNo = "",
        string time = "", string period = "") =>
        new(number, new Dictionary<WorkerImportColumn, string>
        {
            [WorkerImportColumn.FirstName] = first, [WorkerImportColumn.LastName] = last,
            [WorkerImportColumn.Phone] = phone, [WorkerImportColumn.HireDate] = hire,
            [WorkerImportColumn.Properties] = properties, [WorkerImportColumn.Groups] = groups,
            [WorkerImportColumn.Role] = role, [WorkerImportColumn.Language] = language,
            [WorkerImportColumn.Email] = email, [WorkerImportColumn.EmployeeNo] = employeeNo,
            [WorkerImportColumn.TimeRegistration] = time, [WorkerImportColumn.ReferencePeriod] = period
        });

    private static WorkerImportCheckedRow One(WorkerImportFileRow row, WorkerImportLookup? lookup = null) =>
        WorkerImportRules.Check([row], lookup ?? Lookup()).Single();

    private static string[] Codes(WorkerImportCheckedRow row) => row.Issues.Select(x => x.Code).ToArray();

    [Test]
    public void AFullRow_IsKlar_WithOpretsModel()
    {
        var row = One(Row(role: "elev/MEDHJÆLPER", language: "en", email: "mette@example.com", employeeNo: "1021",
            period: "12", groups: "foder; Miljøteam", properties: "bakkevej 14;Søvej 2"));

        Assert.That(row.Status, Is.EqualTo(WorkerImportStatuses.Ok), string.Join(",", Codes(row)));
        Assert.Multiple(() =>
        {
            Assert.That(row.Issues, Is.Empty);
            Assert.That(row.Model.PhoneNumber, Is.EqualTo("+4520112233"));
            Assert.That(row.Model.HireDate, Is.EqualTo(new DateOnly(2026, 3, 1)));
            Assert.That(row.Model.RoleId, Is.EqualTo(6), "by name, ignoring case");
            Assert.That(row.Model.LanguageCode, Is.EqualTo("en-US"));
            Assert.That(row.Model.TagIds, Is.EqualTo(new[] { 10, 11 }));
            Assert.That(row.Model.PropertyIds, Is.EqualTo(new[] { 100, 101 }));
            Assert.That(row.Model.ReferencePeriodMonths, Is.EqualTo(12));
            Assert.That(row.Model.Email, Is.EqualTo("mette@example.com"));
            Assert.That(row.Model.EmployeeNo, Is.EqualTo("1021"));
        });
    }

    [Test]
    public void EmptyOptionalCells_TakeOpretsDefaults()
    {
        var row = One(Row());

        Assert.Multiple(() =>
        {
            Assert.That(row.Model.RoleId, Is.EqualTo(5), "Medarbejder");
            Assert.That(row.RoleName, Is.EqualTo("Medarbejder"));
            Assert.That(row.Model.LanguageCode, Is.EqualTo("da"));
            Assert.That(row.Model.ReferencePeriodMonths, Is.Null, "Opret stores none when none is chosen");
            Assert.That(row.Model.Email, Is.Null);
        });
    }

    [Test]
    public void RoleByKey_Matches() => Assert.That(One(Row(role: "OWNER")).Model.RoleId, Is.EqualTo(1));

    [Test]
    public void NoGroup_IsAWarning_AndTheRowStaysKlar()
    {
        var row = One(Row(groups: ""));

        Assert.That(row.Status, Is.EqualTo(WorkerImportStatuses.Ok));
        Assert.That(row.Issues.Single(), Is.EqualTo(new WorkerImportIssue(ComplianceWorkerErrors.NoGroup, false)));
    }

    [Test]
    public void UnknownGroup_IsAWarning_AndTheKnownOnesAreKept()
    {
        var row = One(Row(groups: "Foder;Gylle"));

        Assert.That(row.Status, Is.EqualTo(WorkerImportStatuses.Ok));
        Assert.That(row.Issues.Single(), Is.EqualTo(new WorkerImportIssue(WorkerImportIssueCodes.GroupNotFound, false, "Gylle")));
        Assert.That(row.Model.TagIds, Is.EqualTo(new[] { 10 }));
        Assert.That(row.Groups, Is.EqualTo(new[] { "Foder", "Gylle" }));
    }

    [Test]
    public void OpretsRequiredFields_GiveOpretsKeys()
    {
        var row = One(Row(first: "", last: " ", phone: "", hire: "", properties: ""));

        Assert.That(row.Status, Is.EqualTo(WorkerImportStatuses.Error));
        Assert.That(Codes(row), Is.EqualTo(new[]
        {
            ComplianceWorkerErrors.FirstNameRequired, ComplianceWorkerErrors.LastNameRequired,
            ComplianceWorkerErrors.PhoneRequired, ComplianceWorkerErrors.HireDateRequired,
            ComplianceWorkerErrors.PropertyRequired
        }));
    }

    [TestCase("4433")]
    [TestCase("+45 2011 223")]
    [TestCase("02011223")]
    [TestCase("phone")]
    public void BadMobile_IsAnError(string phone) =>
        Assert.That(Codes(One(Row(phone: phone))), Is.EqualTo(new[] { WorkerImportIssueCodes.PhoneInvalid }));

    [TestCase("20 11 22 33", "+4520112233")]
    [TestCase("+45 20112233", "+4520112233")]
    [TestCase("004520112233", "+4520112233")]
    [TestCase("2011-2233", "+4520112233")]
    [TestCase("+40 723 556 677", "+40723556677")]
    [TestCase("+380 (50) 111.9008", "+380501119008")]
    public void Mobile_IsReadAsE164(string phone, string e164) =>
        Assert.That(WorkerImportRules.ToE164(phone), Is.EqualTo(e164));

    [Test]
    public void KnownMobile_IsFindesAllerede_AndItsOtherIssuesAreNotShown()
    {
        var row = One(Row(phone: "20 11 22 33", first: "", properties: "Nowhere"), Lookup(phones: ["+4520112233"]));

        Assert.That(row.Status, Is.EqualTo(WorkerImportStatuses.Exists));
        Assert.That(Codes(row), Is.EqualTo(new[] { WorkerImportIssueCodes.Exists }));
    }

    [Test]
    public void SameMobileTwiceInTheFile_TheSecondIsAnError()
    {
        var rows = WorkerImportRules.Check([Row(2), Row(3, phone: "+45 20 11 22 33")], Lookup());

        Assert.That(rows[0].Status, Is.EqualTo(WorkerImportStatuses.Ok));
        Assert.That(Codes(rows[1]), Is.EqualTo(new[] { WorkerImportIssueCodes.PhoneTwiceInFile }));
    }

    [Test]
    public void EmployeeNo_UsedByAnActiveWorkerOrARowAbove_IsAnError()
    {
        var rows = WorkerImportRules.Check(
            [Row(2, employeeNo: "1050"), Row(3, phone: "20112234", employeeNo: "1050"), Row(4, phone: "20112235", employeeNo: "900")],
            Lookup(employeeNos: ["900"]));

        Assert.That(rows.Select(x => x.Status), Is.EqualTo(new[]
        {
            WorkerImportStatuses.Ok, WorkerImportStatuses.Error, WorkerImportStatuses.Error
        }));
        Assert.That(rows[1].Issues.Single().Code, Is.EqualTo(ComplianceWorkerErrors.EmployeeNoInUse));
    }

    [Test]
    public void FileErrors_ComeInSkallensOrder()
    {
        var row = One(Row(email: "louise@", hire: "31-02-2026", role: "Teamleder", language: "pl",
            properties: "Skovvej 9, 7200 Grindsted;Dobbelt", time: "måske", period: "6"));

        Assert.That(Codes(row), Is.EqualTo(new[]
        {
            WorkerImportIssueCodes.EmailInvalid, WorkerImportIssueCodes.HireDateInvalid,
            WorkerImportIssueCodes.RoleNotFound, WorkerImportIssueCodes.LanguageNotFound,
            WorkerImportIssueCodes.PropertyNotFound, WorkerImportIssueCodes.PropertyAmbiguous,
            WorkerImportIssueCodes.TimeRegistrationInvalid, WorkerImportIssueCodes.ReferencePeriodInvalid
        }));
        Assert.That(row.Issues.Where(x => x.Value != null).Select(x => x.Value), Is.EqualTo(new[]
        {
            "Teamleder", "pl", "Skovvej 9, 7200 Grindsted", "Dobbelt"
        }));
    }

    [TestCase("Ja", true)]
    [TestCase("ja", true)]
    [TestCase("Nej", false)]
    [TestCase("", false)]
    public void TimeRegistration_JaIsAWarning_AsOpretCreatesItOff(string text, bool warned)
    {
        var row = One(Row(time: text));

        Assert.That(row.Status, Is.EqualTo(WorkerImportStatuses.Ok));
        Assert.That(Codes(row).Contains(WorkerImportIssueCodes.TimeRegistrationNotSet), Is.EqualTo(warned));
    }

    [TestCase("1-3-2026")]
    [TestCase("01.03.2026")]
    public void HireDate_OtherSeparators_AreRead(string text) =>
        Assert.That(One(Row(hire: text)).Model.HireDate, Is.EqualTo(new DateOnly(2026, 3, 1)));

    [Test]
    public void ShortLanguageCode_ThatMatchesTwo_IsNotGuessed()
    {
        var lookup = Lookup();
        var twoEnglish = new WorkerImportLookup
        {
            Roles = lookup.Roles, DefaultRoleId = lookup.DefaultRoleId, Groups = lookup.Groups,
            Properties = lookup.Properties, LanguageCodes = ["da", "en-US", "en-GB"], Phones = lookup.Phones,
            EmployeeNos = lookup.EmployeeNos
        };

        Assert.That(Codes(One(Row(language: "en"), twoEnglish)), Is.EqualTo(new[] { WorkerImportIssueCodes.LanguageNotFound }));
    }
}
