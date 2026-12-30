// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

// The Halebid section of the compliance report's Rapport (#1517). Every DateTime is UTC with DateTimeKind.Utc; the web
// formats in the browser's zone, the export converts with ComplianceFutureTaskGuard.CopenhagenTimeOf.

/// <summary>A live (not withdrawn) action of the outbreak's risk assessment.</summary>
public sealed record TailBiteReportAction(TailBiteFactor Factor, string Description, string ResponsibleName,
    DateTime FollowUpDate, DateTime? DoneAt, string? DoneByName);

/// <summary>
/// A non-cancelled registration behind the outbreak, once however many pens it covers: Pens are its linked rows' location
/// names in row order joined ", ", Minor/Severe the sums over those rows, ActionTypes the type names joined ", " (empty = none).
/// </summary>
public sealed record TailBiteReportRegistration(int Id, DateTime EffectiveAt, string Pens, int Minor, int Severe,
    string ActionTypes, string RegisteredByName, IReadOnlyList<RegistrationPhoto> Photos);

/// <summary>
/// An outbreak open at some point in the report period. Answers is null when not assessed. Actions total/done and the photo
/// count are derived where shown: Actions.Count, Actions.Count(a => a.DoneAt != null), Registrations.Sum(r => r.Photos.Count).
/// </summary>
public sealed record TailBiteReportOutbreak(int Id, int PropertyId, string PropertyName, string LocationPath, int RuleVersion,
    DateTime OpenedAt, DateTime? AssessedAt, DateTime? ClosedAt, int BittenPigs, int SeverePigs, FactorAnswers? Answers,
    IReadOnlyList<TailBiteReportAction> Actions, IReadOnlyList<TailBiteReportRegistration> Registrations);

public sealed record TailBiteReportTotals(int Outbreaks, int ClosedInPeriod, int BittenPigs, int SeverePigs, int ActionsDone, int ActionsTotal);

public sealed record TailBiteComplianceReport(IReadOnlyList<TailBiteReportOutbreak> Outbreaks, TailBiteReportTotals Totals);
