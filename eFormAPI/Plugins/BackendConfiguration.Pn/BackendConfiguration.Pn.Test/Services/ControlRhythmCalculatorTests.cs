using System.Collections.Generic;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using Microting.eForm.Infrastructure.Constants;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ControlRhythmCalculatorTests
{
    private static ControlRhythmField F(int id, FieldFrequencyUnit? unit, int? every = null) => new(id, unit, every);

    private static ControlRhythmResult Run(int? fbType = null, int? fbEvery = null, params ControlRhythmField[] fields)
        => ControlRhythmCalculator.Compute(fields, fbType, fbEvery);

    [Test]
    public void Compute_OneWeeklyField_Week1()
    {
        var r = Run(null, null, F(1, FieldFrequencyUnit.Month, 1), F(2, FieldFrequencyUnit.Week, 1));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(2, 1)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(2));
        Assert.That(r.FromFallback, Is.False);
        Assert.That(r.SkipReason, Is.Null);
    }

    [Test]
    public void Compute_FewestWeeksWins()
    {
        var r = Run(null, null, F(1, FieldFrequencyUnit.Week, 3), F(2, FieldFrequencyUnit.Week, 2));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(2, 2)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(2));
    }

    [Test]
    public void Compute_WeeksBeatMonths()
    {
        var r = Run(null, null, F(1, FieldFrequencyUnit.Week, 4), F(2, FieldFrequencyUnit.Month, 1));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(2, 4)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(1));
    }

    [Test]
    public void Compute_TiedFields_FirstByDisplayOrderDrives()
    {
        var r = Run(null, null, F(7, FieldFrequencyUnit.Month, 3), F(5, FieldFrequencyUnit.Month, 3));
        Assert.That(r.DrivingFieldId, Is.EqualTo(7));
    }

    [TestCase(1)]
    [TestCase(3)]
    [TestCase(6)]
    public void Compute_FewestMonths(int months)
    {
        var r = Run(null, null, F(1, FieldFrequencyUnit.Month, 12), F(2, FieldFrequencyUnit.Month, months));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(3, months)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(2));
    }

    [Test]
    public void Compute_Month12_IsYear1()
    {
        var r = Run(null, null, F(1, FieldFrequencyUnit.Month, 12));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(4, 1)));
    }

    [Test]
    public void Compute_AltidFieldsDoNotSetRhythm()
    {
        var r = Run(null, null, F(1, null), F(2, FieldFrequencyUnit.Month, 3));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(3, 3)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(2));
        Assert.That(r.FromFallback, Is.False);
    }

    [Test]
    public void Compute_NeverFieldsIgnored()
    {
        var r = Run(null, null, F(1, FieldFrequencyUnit.Never), F(2, FieldFrequencyUnit.Month, 6));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(3, 6)));
    }

    [Test]
    public void Compute_AllAltid_UsesFallback()
    {
        var r = Run(2, 1, F(1, null), F(2, null));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(2, 1)));
        Assert.That(r.FromFallback, Is.True);
        Assert.That(r.DrivingFieldId, Is.Null);
    }

    [Test]
    public void Compute_AllAltid_NoFallback_IsMonth1()
    {
        var r = Run(null, null, F(1, null));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(3, 1)));
        Assert.That(r.FromFallback, Is.True);
    }

    [Test]
    public void Compute_AllNever_Skipped()
    {
        var r = Run(2, 1, F(1, FieldFrequencyUnit.Never), F(2, FieldFrequencyUnit.Never));
        Assert.That(r.Rhythm, Is.Null);
        Assert.That(r.SkipReason, Is.EqualTo("Ingen felter vises"));
        Assert.That(r.FromFallback, Is.False);
    }

    [Test]
    public void Compute_NoFields_Skipped()
    {
        var r = ControlRhythmCalculator.Compute(new List<ControlRhythmField>(), 2, 1);
        Assert.That(r.Rhythm, Is.Null);
        Assert.That(r.SkipReason, Is.EqualTo("Ingen felter vises"));
    }

    [Test]
    public void Compute_AltidAndNeverOnly_UsesFallback()
    {
        var r = Run(2, 2, F(1, null), F(2, FieldFrequencyUnit.Never));
        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(2, 2)));
        Assert.That(r.FromFallback, Is.True);
    }

    [TestCase(2, 1, "Hver uge")]
    [TestCase(2, 2, "Hver 2. uge")]
    [TestCase(3, 1, "Hver måned")]
    [TestCase(3, 3, "Hver 3. måned")]
    [TestCase(4, 1, "Hvert år")]
    public void Text_Danish(int type, int every, string expected)
        => Assert.That(ControlRhythmText.Danish(new ControlRhythm(type, every)), Is.EqualTo(expected));

    [Test]
    public void Text_WithDrivingField_AddsLabelInBrackets()
        => Assert.That(ControlRhythmText.Danish(new ControlRhythm(3, 1), "Vandmåler aflæst"),
            Is.EqualTo("Hver måned (Vandmåler aflæst)"));
}
