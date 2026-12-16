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

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

// Web-admin read models (sub-project 3). Every timestamp is UTC with DateTimeKind.Utc set, so Newtonsoft writes a trailing Z.

// IsManager is the caller's own flag (any of their PropertyWorker rows is a tail-bite manager), filled only by the caller-scoped
// my-properties list; the plugin-admin list is not about one worker and leaves it false.
public sealed record TailBitePropertyStatus(int PropertyId, string Name, bool Enabled, bool IsManager = false);

// A worker can hold more than one PropertyWorker row on a property; the manager toggle sets every one of them.
public sealed record TailBiteWorker(int SiteId, string Name, bool IsManager, IReadOnlyList<int> PropertyWorkerIds);

// A worker on the property for the outbreak page: the SDK site id the actions take and the display name. A resigned worker
// is listed (so a past responsible person keeps a name) but not Assignable: the pickers do not offer them.
public sealed record TailBiteAssignableWorker(int SiteId, string Name, bool Assignable);

public sealed record RuleDto(int Id, int LocationId, int? MinBittenPigs, int? MinSevere, int WindowDays, int CountDepth, int Version,
    DateTime? UpdatedAt);

public sealed record RuleVersionDto(int Version, int LocationId, int? MinBittenPigs, int? MinSevere, int WindowDays, int CountDepth,
    DateTime? ChangedAt);

public sealed record OccupancyDto(int LocationId, int PigCount, TailBiteOccupancySource Source, DateTime ValidFrom);

public sealed record OutbreakRegistrationRow(int RegistrationId, int RowId, int LocationId, DateTime EffectiveAt, int Minor, int Severe,
    IReadOnlyList<int> ActionTypeIds, int SiteId, string SiteName, bool Cancelled, string? CancelReason, int PhotoCount);

// The id and name of an action type a registration names; deleted types included, since a registration keeps its links to them.
public sealed record ActionTypeName(int Id, string Name);

// The outbreak's property travels with its rows, so the page can load the tree, workers and pig counts it needs.
// Photos lists each shown photo once per registration (JSON: photoUuid, registrationId), oldest first; a row's PhotoCount
// counts the same photos, so a registration covering several pens repeats it on each of its rows.
public sealed record OutbreakRegistrations(int PropertyId, IReadOnlyList<OutbreakRegistrationRow> Rows,
    IReadOnlyList<ActionTypeName> ActionTypes, IReadOnlyList<RegistrationPhoto> Photos);

// The registrations list (manager only). From and To are Copenhagen calendar days, both included; null means the last 30 days
// (today and the 29 days before). LocationId takes the whole subtree (a barn includes its sections and pens); a registration
// is found through any of its live rows and lists all of them, in row order. PageSize is capped at 200.
public sealed record RegistrationListQuery(DateTime? From = null, DateTime? To = null, int? LocationId = null, int? SiteId = null,
    bool IncludeCancelled = false, int Page = 1, int PageSize = 50);

public sealed record RegistrationListPen(int LocationId, int Minor, int Severe);

// Imported: an old registration brought over from the eForm (a CountUnknown row or a legacy case id). It is listed, never
// counted (TailBiteCounting); LegacyRawText is what the old form said. OutbreakIds: the live outbreaks its rows are linked to.
public sealed record RegistrationListItem(int RegistrationId, DateTime EffectiveAt, int SiteId, string SiteName, string? Comment,
    IReadOnlyList<RegistrationListPen> Pens, IReadOnlyList<int> ActionTypeIds, int PhotoCount, bool Cancelled, string? CancelReason,
    bool Imported, string? LegacyRawText, IReadOnlyList<int> OutbreakIds);

// Total counts every match, Items holds one page; ActionTypes and Photos cover the page's registrations as in OutbreakRegistrations.
public sealed record RegistrationList(int Total, IReadOnlyList<RegistrationListItem> Items, IReadOnlyList<ActionTypeName> ActionTypes,
    IReadOnlyList<RegistrationPhoto> Photos);
