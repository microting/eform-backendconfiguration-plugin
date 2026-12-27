/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
*/

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Dto;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.ReportFields;

/// <summary>
/// The fields removed from a form in the visual editor that still hold answers. Removing a field sets its
/// WorkflowState to removed but keeps its FieldValues, and <c>Core.Advanced_TemplateFieldReadAll</c> skips
/// removed fields, so every report built on that call would lose those answers. Shared by reports v1/v2
/// and the compliance report's projector (which the logbook and control report read too).
/// </summary>
internal static class AnsweredRemovedFields
{
    /// <summary>
    /// The form's fields plus each field removed from the form that one of the cases has a non-empty answer
    /// in, placed among its siblings by DisplayIndex: an answer given before the field was removed keeps its
    /// column. A removed field of an excluded type gets no column, so it is not added either.
    /// Returns <paramref name="fields"/> itself when nothing is added.
    /// </summary>
    /// <param name="uploadIsAnswer">
    /// Also count a FieldValue with an uploaded file as an answer, whatever its Value: the answer of a
    /// picture field is its upload. Reports v1/v2 count the Value only.
    /// </param>
    internal static async Task<List<FieldDto>> MergeAsync(MicrotingDbContext sdkDbContext,
        List<FieldDto> fields, int checkListId, List<int> caseIds, List<string> excludedFieldTypes,
        Language language, bool uploadIsAnswer = false)
    {
        if (caseIds.Count == 0)
        {
            return fields;
        }

        var checkListIds = new List<int?> { checkListId };
        var levelIds = new List<int?> { checkListId };
        while (levelIds.Count > 0)
        {
            levelIds = await sdkDbContext.CheckLists.Where(x => levelIds.Contains(x.ParentId))
                .Select(x => (int?)x.Id).ToListAsync();
            checkListIds.AddRange(levelIds);
        }

        // The SDK reads the children of a live field group whatever their state, so a removed child can be
        // among the shown fields already.
        var shownFieldIds = fields.Select(x => x.Id).ToList();
        var removedFieldIds = await sdkDbContext.Fields
            .Where(x => checkListIds.Contains(x.CheckListId) && x.WorkflowState == Constants.WorkflowStates.Removed
                        && !shownFieldIds.Contains(x.Id))
            .Select(x => (int?)x.Id)
            .ToListAsync();
        if (removedFieldIds.Count == 0)
        {
            return fields;
        }

        // FieldId leads: FieldValues has no index on CaseId (#1160).
        var answers = sdkDbContext.FieldValues
            .Where(x => removedFieldIds.Contains(x.FieldId) && caseIds.Contains(x.CaseId!.Value)
                        && x.WorkflowState != Constants.WorkflowStates.Removed);
        answers = uploadIsAnswer
            ? answers.Where(x => (x.Value != null && x.Value != "") || x.UploadedDataId != null)
            : answers.Where(x => x.Value != null && x.Value != "");
        var answeredFieldIds = await answers
            .Select(x => x.FieldId!.Value)
            .Distinct()
            .ToListAsync();
        // A field with no type cannot be given a column (and would throw below).
        var answeredFields = await sdkDbContext.Fields.Include(x => x.FieldType)
            .Where(x => answeredFieldIds.Contains(x.Id) && x.FieldTypeId != null && x.FieldType != null
                        && !excludedFieldTypes.Contains(x.FieldType.Type))
            .OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id)
            .ToListAsync();
        if (answeredFields.Count == 0)
        {
            return fields;
        }

        var places = await sdkDbContext.Fields.Where(x => shownFieldIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => (x.ParentFieldId, x.DisplayIndex));
        var result = fields.ToList();
        foreach (var field in answeredFields)
        {
            var translation = await sdkDbContext.FieldTranslations.Where(x => x.FieldId == field.Id)
                .OrderBy(x => x.LanguageId == language.Id ? 0 : 1).FirstOrDefaultAsync();
            var fieldDto = new FieldDto(field.Id, translation?.Text, translation?.Description,
                field.FieldTypeId!.Value, field.FieldType.Type, field.CheckListId!.Value);

            bool IsSibling(FieldDto x) =>
                x.CheckListId == fieldDto.CheckListId && places[x.Id].ParentFieldId == field.ParentFieldId;

            int at;
            var before = result.FindLastIndex(x => IsSibling(x) && places[x.Id].DisplayIndex <= field.DisplayIndex);
            if (before >= 0)
            {
                // past the children of a field group
                at = before + 1;
                while (at < result.Count && places[result[at].Id].ParentFieldId == result[before].Id)
                {
                    at++;
                }
            }
            else
            {
                var firstSibling = result.FindIndex(IsSibling);
                var lastOfCheckList = result.FindLastIndex(x => x.CheckListId == fieldDto.CheckListId);
                if (firstSibling >= 0)
                {
                    at = firstSibling;
                }
                else if (lastOfCheckList >= 0)
                {
                    at = lastOfCheckList + 1;
                }
                else
                {
                    at = result.Count;
                }
            }

            result.Insert(at, fieldDto);
            places[field.Id] = (field.ParentFieldId, field.DisplayIndex);
        }

        return result;
    }
}
