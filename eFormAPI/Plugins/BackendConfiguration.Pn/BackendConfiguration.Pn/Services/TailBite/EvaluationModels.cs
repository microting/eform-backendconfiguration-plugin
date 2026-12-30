// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;

public sealed record EvalLocation(int Id, int? ParentId);
public sealed record EvalRule(int Id, int Version, int LocationId, int? MinBittenPigs, int? MinSevere, int WindowDays, int CountDepth);
public sealed record EvalRow(int RowId, int LocationId, DateTime EffectiveAt, int Minor, int Severe, bool Cancelled, bool LinkedToClosed);
public sealed record EvalOpenOutbreak(int OutbreakId, int LocationId);
public sealed record EvaluationSnapshot(
    IReadOnlyDictionary<int, EvalLocation> Locations,   // ALL locations of the property, incl. soft-deleted
    IReadOnlyList<EvalRule> Rules,                       // non-removed rules
    IReadOnlyList<EvalRow> Rows,                         // rows incl. the new ones
    IReadOnlyList<EvalOpenOutbreak> OpenOutbreaks);
public abstract record EvalDecision;
public sealed record JoinOutbreak(int OutbreakId, IReadOnlyList<int> RowIds) : EvalDecision;
public sealed record OpenNewOutbreak(int SummingLocationId, int RuleId, int RuleVersion, DateTime OpenedAt, IReadOnlyList<int> RowIds) : EvalDecision;
