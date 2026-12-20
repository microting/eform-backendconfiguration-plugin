#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using NUnit.Framework;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The office's answers to one round (p4s4): what is refused, with the field's label, and the value each answer is
/// stored as (the app's format). Pure: no database.
/// </summary>
[TestFixture]
public class OfficeAnswerValidatorTests
{
    private static OfficeRegistrationFieldModel Field(int id, string type, string label, bool required = false,
        params string[] optionKeys) => new()
    {
        FieldId = id, FieldType = type, Label = label, Required = required,
        OfficeCanFill = OfficeAnswerValidator.OfficeCanFill(type),
        Options = optionKeys.Select(k => new OfficeRegistrationOptionModel { Key = k, Text = $"Valg {k}" }).ToList()
    };

    private static OfficeRegistrationAnswerModel Answer(int fieldId, string? value, bool deviation = false,
        string? note = null) => new() { FieldId = fieldId, Value = value, Deviation = deviation, DeviationNote = note };

    private static OfficeAnswerValidation Validate(OfficeRegistrationFieldModel field,
        params OfficeRegistrationAnswerModel[] answers) =>
        OfficeAnswerValidator.Validate([field], answers, null);

    [Test]
    public void Validate_RequiredMissing_RefusedWithLabel()
    {
        var result = OfficeAnswerValidator.Validate(
            [Field(1, FieldTypes.Number, "Måleraflæsning", required: true), Field(2, FieldTypes.CheckBox, "Utæt", required: true)],
            [Answer(1, "  "), Answer(2, "unchecked")], null);

        Assert.That(result.Errors, Is.EqualTo(new[]
        {
            new OfficeAnswerError(ComplianceOfficeRegistrationErrors.FieldRequired, "Måleraflæsning"),
            new OfficeAnswerError(ComplianceOfficeRegistrationErrors.FieldRequired, "Utæt")
        }), "a required CheckBox must be ticked");
        Assert.That(result.Values, Is.Empty);
    }

    [Test]
    public void Validate_PictureRequired_NotEnforced()
    {
        var picture = Field(1, FieldTypes.Picture, "Foto", required: true);

        var result = Validate(picture, Answer(1, "some-photo.jpg"));

        Assert.That(picture.OfficeCanFill, Is.False, "a photo is taken in the app");
        Assert.That(result.Errors, Is.Empty);
        Assert.That(result.Values, Is.Empty, "a Picture takes no value from the office");
    }

    [TestCase("2,5", "2.5")]
    [TestCase("2.5", "2.5")]
    [TestCase(" -3 ", "-3")]
    public void Validate_NumberWithComma_StoredInvariant(string typed, string stored)
    {
        var result = Validate(Field(1, FieldTypes.Number, "Måleraflæsning"), Answer(1, typed));

        Assert.That(result.Errors, Is.Empty);
        Assert.That(result.Values, Is.EqualTo(new Dictionary<int, string> { [1] = stored }));
    }

    [TestCase("abc")]
    [TestCase("1.000,5")]
    [TestCase("1e3")]
    public void Validate_NumberNotParsable_Refused(string typed)
    {
        var result = Validate(Field(1, FieldTypes.Number, "Måleraflæsning"), Answer(1, typed));

        Assert.That(result.Errors, Is.EqualTo(new[]
            { new OfficeAnswerError(ComplianceOfficeRegistrationErrors.FieldNotNumber, "Måleraflæsning") }));
        Assert.That(result.Values, Is.Empty);
    }

    [Test]
    public void Validate_UnknownOptionKey_Refused()
    {
        var single = Validate(Field(1, FieldTypes.SingleSelect, "Tilstand", false, "1", "2"), Answer(1, "3"));
        var multi = Validate(Field(1, FieldTypes.MultiSelect, "Fejl", false, "1", "2"), Answer(1, "1|9"));
        var unknownField = Validate(Field(1, FieldTypes.Text, "Bemærkning"), Answer(77, "x"));

        Assert.That(single.Errors, Is.EqualTo(new[]
            { new OfficeAnswerError(ComplianceOfficeRegistrationErrors.FieldUnknownOption, "Tilstand") }));
        Assert.That(multi.Errors, Is.EqualTo(new[]
            { new OfficeAnswerError(ComplianceOfficeRegistrationErrors.FieldUnknownOption, "Fejl") }));
        Assert.That(unknownField.Errors, Is.EqualTo(new[]
            { new OfficeAnswerError(ComplianceOfficeRegistrationErrors.UnknownField, null) }));
    }

    [Test]
    public void Validate_DeviationWithoutNote_Refused()
    {
        var withoutNote = Validate(Field(1, FieldTypes.Number, "Måleraflæsning"), Answer(1, "2", true, "  "));
        var tooLong = Validate(Field(1, FieldTypes.Number, "Måleraflæsning"), Answer(1, "2", true, new string('x', 1001)));
        var withNote = Validate(Field(1, FieldTypes.Picture, "Foto"), Answer(1, null, true, " Revne i gulvet "));

        Assert.That(withoutNote.Errors, Is.EqualTo(new[]
            { new OfficeAnswerError(ComplianceOfficeRegistrationErrors.DeviationNoteRequired, "Måleraflæsning") }));
        Assert.That(tooLong.Errors, Is.EqualTo(new[]
            { new OfficeAnswerError(ComplianceOfficeRegistrationErrors.NoteTooLong, "Måleraflæsning") }));
        Assert.That(withNote.Errors, Is.Empty, "a deviation may be noted on any field, a Picture too");
        Assert.That(withNote.Deviations, Is.EqualTo(new[] { new OfficeDeviation(1, "Revne i gulvet") }));
    }

    [Test]
    public void Validate_CanonicalValues_AsTheAppStoresThem()
    {
        var result = OfficeAnswerValidator.Validate(
        [
            Field(1, FieldTypes.CheckBox, "Utæt"), Field(2, FieldTypes.SingleSelect, "Tilstand", false, "1", "2"),
            Field(3, FieldTypes.MultiSelect, "Fejl", false, "1", "2", "3"), Field(4, FieldTypes.Date, "Dato"),
            Field(5, FieldTypes.Text, "Bemærkning"), Field(6, FieldTypes.Comment, "Kommentar")
        ],
        [
            Answer(1, "true"), Answer(2, "2"), Answer(3, "3| 1 |3"), Answer(4, "2025-02-11"),
            Answer(5, " fint "), Answer(6, "")
        ], null);

        Assert.That(result.Errors, Is.Empty);
        Assert.That(result.Values, Is.EqualTo(new Dictionary<int, string>
        {
            [1] = "checked", [2] = "2", [3] = "3|1", [4] = "2025-02-11", [5] = "fint"
        }), "an empty answer is not sent");
    }

    [TestCase("02/03/2025")]
    [TestCase("11-02-2025")]
    [TestCase("2025-02-11 08:00")]
    [TestCase("2025-02-11T00:00:00+01:00")]
    [TestCase("2025-02-11T00:00:00Z")]
    public void Validate_DateNotDateOnly_Refused(string raw)
    {
        var result = OfficeAnswerValidator.Validate([Field(4, FieldTypes.Date, "Dato")], [Answer(4, raw)], null);

        Assert.That(result.Errors, Is.EqualTo(new[]
            { new OfficeAnswerError(ComplianceOfficeRegistrationErrors.FieldInvalidValue, "Dato") }));
    }

    [Test]
    public void Validate_NoteOver1000_Refused()
    {
        var result = OfficeAnswerValidator.Validate([], [], new string('x', 1001));

        Assert.That(result.Errors, Is.EqualTo(new[]
            { new OfficeAnswerError(ComplianceOfficeRegistrationErrors.NoteTooLong, null) }));
    }
}
