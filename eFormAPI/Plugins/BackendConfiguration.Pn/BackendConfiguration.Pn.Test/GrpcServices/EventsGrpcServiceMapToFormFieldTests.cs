using System.Collections.Generic;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microting.eForm.Dto;
using Microting.eForm.Infrastructure.Models;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.GrpcServices;

/// <summary>
/// Wire mapping of EntitySelect / EntitySearch in <see cref="EventsGrpcService.MapToFormField"/>:
/// the entity group id and the readable name travel with the answer, and an
/// unanswered field sends <c>""</c> instead of the template default <c>"0"</c>.
/// </summary>
[TestFixture]
public class EventsGrpcServiceMapToFormFieldTests
{
    private static Field EntityField(string type, int? groupId, string templateDefault,
        List<FieldValue>? fieldValues)
    {
        return new Field
        {
            Id = 7,
            Label = "Pump",
            Description = new CDataValue { InderValue = string.Empty },
            FieldType = type,
            FieldValue = templateDefault,
            EntityGroupId = groupId,
            FieldValues = fieldValues!,
            KeyValuePairList = null!
        };
    }

    private static List<FieldValue> Answer(string? value, string? readable)
    {
        return new List<FieldValue> { new() { Value = value!, ValueReadable = readable! } };
    }

    [Test]
    public void EntitySelect_Answered_SendsGroupIdValueAndReadable()
    {
        var field = EventsGrpcService.MapToFormField(
            EntityField("EntitySelect", 4242, "0", Answer("17", "Pump A")));

        Assert.That(field.FieldType, Is.EqualTo("EntitySelect"));
        Assert.That(field.EntityGroupId, Is.EqualTo(4242));
        Assert.That(field.Value, Is.EqualTo("17"));
        Assert.That(field.ValueReadable, Is.EqualTo("Pump A"));
    }

    [Test]
    public void EntitySearch_Unanswered_SendsEmptyValueNotTemplateZero()
    {
        var field = EventsGrpcService.MapToFormField(
            EntityField("EntitySearch", 4242, "0", Answer(null, null)));

        Assert.That(field.FieldType, Is.EqualTo("EntitySearch"));
        Assert.That(field.EntityGroupId, Is.EqualTo(4242));
        Assert.That(field.Value, Is.EqualTo(string.Empty));
        Assert.That(field.ValueReadable, Is.EqualTo(string.Empty));
    }

    [Test]
    public void EntitySelect_NoFieldValues_SendsEmptyValue()
    {
        var field = EventsGrpcService.MapToFormField(
            EntityField("EntitySelect", 4242, "0", null));

        Assert.That(field.EntityGroupId, Is.EqualTo(4242));
        Assert.That(field.Value, Is.EqualTo(string.Empty));
        Assert.That(field.ValueReadable, Is.EqualTo(string.Empty));
    }

    [Test]
    public void EntitySelect_PerCaseZero_IsUnanswered()
    {
        var field = EventsGrpcService.MapToFormField(
            EntityField("EntitySelect", 4242, "0", Answer("0", "stale name")));

        Assert.That(field.EntityGroupId, Is.EqualTo(4242));
        Assert.That(field.Value, Is.EqualTo(string.Empty));
        Assert.That(field.ValueReadable, Is.EqualTo(string.Empty));
    }

    [Test]
    public void EntitySelect_NullGroupId_SendsZero()
    {
        var field = EventsGrpcService.MapToFormField(
            EntityField("EntitySelect", null, "0", Answer("17", "Pump A")));

        Assert.That(field.EntityGroupId, Is.EqualTo(0));
        Assert.That(field.Value, Is.EqualTo("17"));
        Assert.That(field.ValueReadable, Is.EqualTo("Pump A"));
    }

    [Test]
    public void Text_WithValueReadable_LeavesEntityFieldsUnset()
    {
        var field = EventsGrpcService.MapToFormField(
            EntityField("Text", 4242, "default", Answer("typed", "readable")));

        Assert.That(field.FieldType, Is.EqualTo("Text"));
        Assert.That(field.EntityGroupId, Is.EqualTo(0));
        Assert.That(field.ValueReadable, Is.EqualTo(string.Empty));
        Assert.That(field.Value, Is.EqualTo("typed"));
    }
}
