using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microting.eForm.Infrastructure.Models;
using SdkField = Microting.eForm.Infrastructure.Data.Entities.Field;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// Shows a template form as the app would draw it. Each field goes through
/// <see cref="EventsGrpcService.MapToFormField"/>, so the preview and the app
/// can not drift apart; the unit and limits come from the SDK field row.
/// </summary>
internal static class ComplianceTemplatePreviewMapper
{
    internal static List<CompliancePreviewFieldModel> Map(ReplyElement templateRead,
        IReadOnlyDictionary<int, SdkField> sdkFieldsById)
    {
        var items = new List<DataItem>();
        foreach (var element in templateRead.ElementList ?? new List<Element>())
        {
            EventsGrpcService.CollectDataItems(element, items);
        }

        return items.Select(item => ToPreviewField(item, sdkFieldsById)).ToList();
    }

    private static CompliancePreviewFieldModel ToPreviewField(DataItem item,
        IReadOnlyDictionary<int, SdkField> sdkFieldsById)
    {
        var mapped = EventsGrpcService.MapToFormField(item);
        sdkFieldsById.TryGetValue(item.Id, out var sdkField);
        var unitName = string.IsNullOrEmpty(sdkField?.UnitName) ? null : sdkField.UnitName;

        return new CompliancePreviewFieldModel
        {
            Id = mapped.Id,
            Label = mapped.Label,
            Description = mapped.Description,
            FieldType = mapped.FieldType,
            Required = mapped.Required,
            Options = mapped.Options.ToList(),
            UnitName = unitName,
            MinValue = sdkField?.MinValue,
            MaxValue = sdkField?.MaxValue,
            DecimalCount = sdkField?.DecimalCount,
            DisplayLabel = unitName == null ? mapped.Label : $"{mapped.Label} ({unitName})"
        };
    }
}
