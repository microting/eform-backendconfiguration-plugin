#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Linq;
using Infrastructure.Models.ComplianceWorkers;

/// <summary>The rules of Opret, Redigér and Ophør that need no database (R9). Each returns the refusal keys, in order.</summary>
public static class WorkerValidation
{
    public const int MaxReasonTextLength = 250;

    public static IReadOnlyList<int> ReferencePeriods { get; } = [4, 12];

    public static List<string> Save(WorkerSaveModel model, bool isCreate)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(model.FirstName))
        {
            errors.Add(ComplianceWorkerErrors.FirstNameRequired);
        }

        if (string.IsNullOrWhiteSpace(model.LastName))
        {
            errors.Add(ComplianceWorkerErrors.LastNameRequired);
        }

        // Mobile and "Ansættelsesdato" are required on Opret only: a worker made before the view may have neither.
        if (isCreate)
        {
            if (string.IsNullOrWhiteSpace(model.PhoneNumber))
            {
                errors.Add(ComplianceWorkerErrors.PhoneRequired);
            }

            if (model.HireDate == null)
            {
                errors.Add(ComplianceWorkerErrors.HireDateRequired);
            }
        }

        if (model.PropertyIds == null || model.PropertyIds.Count == 0)
        {
            errors.Add(ComplianceWorkerErrors.PropertyRequired);
        }

        if (model.ReferencePeriodMonths is { } months && !ReferencePeriods.Contains(months))
        {
            errors.Add(ComplianceWorkerErrors.ReferencePeriodInvalid);
        }

        return errors;
    }

    public static List<string> Resign(WorkerResignModel model)
    {
        var errors = new List<string>();
        if (model.ResignedAt == null)
        {
            errors.Add(ComplianceWorkerErrors.ResignDateRequired);
        }

        // "Årsag (valgfri)": no reason is allowed; a given one must be known.
        if (model.Reason is { } reason && !Enum.IsDefined((WorkerResignReason)reason))
        {
            errors.Add(ComplianceWorkerErrors.ResignReasonInvalid);
            return errors;
        }

        var hasText = !string.IsNullOrWhiteSpace(model.ReasonText);
        var isOther = model.Reason == (short)WorkerResignReason.Other;
        if (isOther != hasText || (hasText && model.ReasonText!.Trim().Length > MaxReasonTextLength))
        {
            errors.Add(ComplianceWorkerErrors.ResignReasonTextInvalid);
        }

        return errors;
    }
}
