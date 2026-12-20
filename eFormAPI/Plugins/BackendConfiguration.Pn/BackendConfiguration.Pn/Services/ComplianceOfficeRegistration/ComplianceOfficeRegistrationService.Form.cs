#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.FieldFrequency;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.Case.CaseEdit;

namespace BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;

/// <summary>The round's form as the app shows it, and the reply built from the office's answers.</summary>
internal sealed partial class ComplianceOfficeRegistrationService
{
    /// <summary>The case as the user's language reads it, its fields (left-out ones not) and each field's value row.</summary>
    private sealed record RoundForm(ReplyElement Reply, List<OfficeRegistrationFieldModel> Fields,
        IReadOnlyDictionary<int, int> FieldValueIds);

    /// <remarks>
    /// <c>CaseRead</c> makes a missing FieldValue row (as the host's case edit does when it opens a case), so a
    /// refusal after this read has written no plugin row, but may have added empty SDK value rows.
    /// </remarks>
    private async Task<RoundForm> FormAsync(eFormCore.Core core, MicrotingDbContext sdk, int caseId,
        CancellationToken ct)
    {
        var language = await userService.GetCurrentUserLanguage().ConfigureAwait(false);
        var reply = language == null ? null : await core.CaseRead(caseId, language).ConfigureAwait(false);
        if (reply == null)
        {
            // A form without the user's language: the Danish texts.
            var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
            var danish = await sdk.Languages.AsNoTracking().FirstAsync(x => x.Id == danishId, ct).ConfigureAwait(false);
            reply = await core.CaseRead(caseId, danish).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"The SDK case {caseId} could not be read");
        }

        var leftOut = await LeftOutFields.ReadAsync(core, caseId, logger, ct).ConfigureAwait(false);
        var fields = FieldsOf(reply.ElementList).Where(x => !leftOut.Contains(x.Id)).ToList();
        var fieldIds = fields.Select(x => x.Id).ToList();
        var limits = await sdk.Fields.AsNoTracking().Where(x => fieldIds.Contains(x.Id))
            .Select(x => new { x.Id, x.UnitName, x.MinValue, x.MaxValue, x.DecimalCount })
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);

        var models = fields.Select(field =>
        {
            var limit = limits.GetValueOrDefault(field.Id);
            var canFill = OfficeAnswerValidator.OfficeCanFill(field.FieldType);
            return new OfficeRegistrationFieldModel
            {
                FieldId = field.Id,
                Label = field.Label ?? "",
                Description = field.Description?.InderValue,
                FieldType = field.FieldType ?? "",
                Required = canFill && field.Mandatory,
                OfficeCanFill = canFill,
                Options = (field.KeyValuePairList ?? [])
                    .OrderBy(x => int.TryParse(x.DisplayOrder, out var order) ? order : int.MaxValue)
                    .Select(x => new OfficeRegistrationOptionModel { Key = x.Key, Text = x.Value ?? "" })
                    .ToList(),
                Unit = string.IsNullOrEmpty(limit?.UnitName) ? null : limit.UnitName,
                MinValue = string.IsNullOrEmpty(limit?.MinValue) ? null : limit.MinValue,
                MaxValue = string.IsNullOrEmpty(limit?.MaxValue) ? null : limit.MaxValue,
                Decimals = limit?.DecimalCount
            };
        }).ToList();
        var valueIds = fields.Where(x => x.FieldValues is { Count: > 0 })
            .ToDictionary(x => x.Id, x => x.FieldValues[0].Id);
        return new RoundForm(reply, models, valueIds);
    }

    /// <summary>Every field of the case in form order; a group's fields stand in for the group.</summary>
    private static IEnumerable<Field> FieldsOf(IEnumerable<Element> elements) =>
        elements.SelectMany(element => element switch
        {
            GroupElement group => FieldsOf(group.ElementList ?? []),
            CheckListValue page => FieldsOf(page.DataItemList),
            DataElement page => FieldsOf(page.DataItemList),
            _ => []
        });

    private static IEnumerable<Field> FieldsOf(IEnumerable<DataItem>? items) =>
        (items ?? []).SelectMany(item => item switch
        {
            Field field => [field],
            FieldContainer group => FieldsOf(group.DataItemList),
            _ => Enumerable.Empty<Field>()
        });

    /// <summary>
    /// One element as the host's case edit sends it (<c>case-edit-element.component.ts</c>): its id, status and one
    /// field per answered data item, whose value row is the SDK FieldValue's id. Unanswered fields are not sent.
    /// </summary>
    private static CaseEditRequest EditRequest(Element element, IReadOnlyDictionary<int, string> values,
        IReadOnlyDictionary<int, int> valueIds)
    {
        var request = new CaseEditRequest { Id = element.Id, Fields = [], GroupFields = [], ElementList = [] };
        switch (element)
        {
            case GroupElement group:
                request.ElementList = (group.ElementList ?? []).Select(x => EditRequest(x, values, valueIds)).ToList();
                break;
            case CheckListValue page:
                request.Status = page.Status;
                request.Fields = Answered(page.DataItemList, values, valueIds);
                break;
            case DataElement page:
                request.Fields = Answered(page.DataItemList, values, valueIds);
                break;
        }

        return request;
    }

    private static List<CaseEditRequestField> Answered(IEnumerable<DataItem>? items,
        IReadOnlyDictionary<int, string> values, IReadOnlyDictionary<int, int> valueIds) =>
        FieldsOf(items)
            .Where(x => values.ContainsKey(x.Id) && valueIds.ContainsKey(x.Id))
            .Select(x => new CaseEditRequestField
            {
                FieldType = x.FieldType,
                FieldValues =
                [
                    new CaseEditRequestFieldValue { FieldId = valueIds[x.Id], Value = values[x.Id], FieldType = x.FieldType }
                ]
            })
            .ToList();
}
