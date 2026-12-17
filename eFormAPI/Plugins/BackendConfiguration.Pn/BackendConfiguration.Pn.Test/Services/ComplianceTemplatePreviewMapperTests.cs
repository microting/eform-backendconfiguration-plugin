using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microting.eForm.Dto;
using Microting.eForm.Infrastructure.Models;
using NUnit.Framework;
using SdkField = Microting.eForm.Infrastructure.Data.Entities.Field;
using SdkKeyValuePair = Microting.eForm.Dto.KeyValuePair;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ComplianceTemplatePreviewMapperTests
{
    private static readonly IReadOnlyDictionary<int, SdkField> NoSdkFields = new Dictionary<int, SdkField>();

    private static Field Item(int id, string type, string label, bool mandatory = false,
        List<SdkKeyValuePair>? options = null)
    {
        return new Field
        {
            Id = id,
            Label = label,
            Description = new CDataValue { InderValue = $"{label} description" },
            Mandatory = mandatory,
            FieldType = type,
            FieldValue = string.Empty,
            FieldValues = new List<FieldValue>(),
            KeyValuePairList = options!
        };
    }

    private static ReplyElement Form(params DataItem[] items)
    {
        var form = new ReplyElement();
        form.ElementList.Add(new DataElement(1, "Page", 1, "", false, false, false, false, "", false,
            new List<DataItemGroup>(), items.ToList()));
        return form;
    }

    [Test]
    public void Map_EachOfTheEightTypes_EqualsMapToFormField()
    {
        var items = new DataItem[]
        {
            Item(1, "Text", "Text label", true),
            Item(2, "Number", "Number label"),
            Item(3, "CheckBox", "Check label"),
            Item(4, "SingleSelect", "Single label", false, new List<SdkKeyValuePair>
            {
                new("a", "Alpha", false, "1"), new("b", "Beta", false, "2")
            }),
            Item(5, "MultiSelect", "Multi label", true, new List<SdkKeyValuePair>
            {
                new("x", "Ex", false, "2"), new("y", "Why", false, "1")
            }),
            Item(6, "Date", "Date label"),
            Item(7, "Comment", "Comment label"),
            Item(8, "Picture", "Picture label")
        };

        var result = ComplianceTemplatePreviewMapper.Map(Form(items), NoSdkFields);

        Assert.That(result, Has.Count.EqualTo(8));
        for (var i = 0; i < items.Length; i++)
        {
            var expected = EventsGrpcService.MapToFormField(items[i]);
            Assert.That(result[i].Id, Is.EqualTo(expected.Id));
            Assert.That(result[i].Label, Is.EqualTo(expected.Label));
            Assert.That(result[i].Description, Is.EqualTo(expected.Description));
            Assert.That(result[i].FieldType, Is.EqualTo(expected.FieldType));
            Assert.That(result[i].Required, Is.EqualTo(expected.Required));
            Assert.That(result[i].Options, Is.EqualTo(expected.Options.ToList()));
        }

        Assert.That(result.Select(r => r.FieldType), Is.EqualTo(new[]
        {
            "Text", "Number", "CheckBox", "SingleSelect", "MultiSelect", "Date", "Comment", "Picture"
        }));
        Assert.That(result[3].Options, Is.EqualTo(new[] { "Alpha", "Beta" }));
    }

    [Test]
    public void Map_Number_AddsUnitLimitsAndDisplayLabel()
    {
        var sdkFields = new Dictionary<int, SdkField>
        {
            [2] = new() { Id = 2, UnitName = "m³", MinValue = "0", MaxValue = "300", DecimalCount = 2 }
        };

        var result = ComplianceTemplatePreviewMapper.Map(
            Form(Item(2, "Number", "Vandmåler aflæst")), sdkFields);

        Assert.That(result, Has.Count.EqualTo(1));
        Assert.That(result[0].UnitName, Is.EqualTo("m³"));
        Assert.That(result[0].MinValue, Is.EqualTo("0"));
        Assert.That(result[0].MaxValue, Is.EqualTo("300"));
        Assert.That(result[0].DecimalCount, Is.EqualTo(2));
        Assert.That(result[0].DisplayLabel, Is.EqualTo("Vandmåler aflæst (m³)"));
    }

    [Test]
    public void Map_NoUnit_DisplayLabelIsLabel()
    {
        var sdkFields = new Dictionary<int, SdkField> { [1] = new() { Id = 1, UnitName = "" } };

        var result = ComplianceTemplatePreviewMapper.Map(
            Form(Item(1, "Text", "Navn"), Item(2, "Number", "Antal")), sdkFields);

        Assert.That(result.Select(r => r.DisplayLabel), Is.EqualTo(new[] { "Navn", "Antal" }));
        Assert.That(result[1].UnitName, Is.Null);
    }

    [Test]
    public void Map_KeepsFieldOrder()
    {
        var result = ComplianceTemplatePreviewMapper.Map(
            Form(Item(30, "Text", "C"), Item(10, "Text", "A"), Item(20, "Text", "B")), NoSdkFields);

        Assert.That(result.Select(r => r.Id), Is.EqualTo(new[] { 30, 10, 20 }));
    }

    private static DataElement Page(int id, List<DataItem> items, List<DataItemGroup>? groups = null) =>
        new(id, "Page", id, "", false, false, false, false, "", false, groups ?? new List<DataItemGroup>(), items);

    private static GroupElement Group(int id, params Element[] children) =>
        new(id, "Group", id, "", false, false, false, false, "", false, children.ToList());

    private static ReplyElement FormOf(params Element[] elements)
    {
        var form = new ReplyElement();
        form.ElementList.AddRange(elements);
        return form;
    }

    // The preview must list the fields in the order the app gets them.
    private static void AssertSameOrderAsTheApp(ReplyElement form, params int[] expectedIds)
    {
        var app = new List<FormField>();
        foreach (var element in form.ElementList)
        {
            EventsGrpcService.CollectFieldsFromElement(element, app);
        }

        var preview = ComplianceTemplatePreviewMapper.Map(form, NoSdkFields);

        Assert.That(app.Select(f => f.Id), Is.EqualTo(expectedIds));
        Assert.That(preview.Select(f => f.Id), Is.EqualTo(app.Select(f => f.Id)));
        Assert.That(preview.Select(f => f.Label), Is.EqualTo(app.Select(f => f.Label)));
    }

    [Test]
    public void Map_NestedGroupElement_WalksBothLevelsInOrder()
    {
        var form = FormOf(
            Group(1,
                Page(2, new List<DataItem> { Item(10, "Text", "A") }),
                Group(3,
                    Page(4, new List<DataItem> { Item(20, "Text", "B"), Item(21, "Text", "C") })),
                Page(5, new List<DataItem> { Item(30, "Text", "D") })),
            Page(6, new List<DataItem> { Item(40, "Text", "E") }));

        AssertSameOrderAsTheApp(form, 10, 20, 21, 30, 40);
    }

    [Test]
    public void Map_DataItemGroup_ItemsOfTheGroupAreIncluded()
    {
        var groups = new List<DataItemGroup>
        {
            new FieldGroup("1", "G1", "", "", 1, "", new List<DataItem> { Item(21, "Text", "G1a"), Item(22, "Text", "G1b") }),
            new FieldGroup("2", "G2", "", "", 2, "", new List<DataItem> { Item(23, "Text", "G2a") })
        };
        var form = FormOf(Page(1, new List<DataItem> { Item(11, "Text", "Own") }, groups));

        AssertSameOrderAsTheApp(form, 11, 21, 22, 23);
    }

    [Test]
    public void Map_CheckListValue_ItemsAndGroupItemsAreIncluded()
    {
        var groups = new List<DataItemGroup>
        {
            new FieldGroup("1", "G", "", "", 1, "", new List<DataItem> { Item(2, "Text", "InGroup") })
        };
        var checkListValue = new CheckListValue(Page(1, new List<DataItem> { Item(1, "Text", "Own") }, groups),
            "Completed");

        AssertSameOrderAsTheApp(FormOf(checkListValue), 1, 2);
    }

    [Test]
    public void Map_OwnItemsComeBeforeGroupItems_EvenWhenIdsAreHigher()
    {
        var groups = new List<DataItemGroup>
        {
            new FieldGroup("1", "G", "", "", 1, "", new List<DataItem> { Item(1, "Text", "InGroup") })
        };
        var form = FormOf(Page(1, new List<DataItem> { Item(9, "Text", "Own") }, groups));

        AssertSameOrderAsTheApp(form, 9, 1);
    }
}
