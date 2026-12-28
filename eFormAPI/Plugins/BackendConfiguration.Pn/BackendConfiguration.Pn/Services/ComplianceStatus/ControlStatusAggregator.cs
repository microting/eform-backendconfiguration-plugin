#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceStatus;

/// <summary>A control set, as the set table lists it.</summary>
internal sealed record StatusSet(int SetId, string Name, bool IsLocked);

/// <summary>
/// One current Main link. <paramref name="PlanningIds"/> holds every planning id of the control's key: all
/// generations, Main and OwnPoints, so own points and earlier generations roll into the one control.
/// <paramref name="FolderId"/> is the template's top-level folder, 0 for none. <paramref name="LocationKey"/> is
/// the place's id (also its PropertyLocationId), 0 for the whole property.
/// </summary>
internal sealed record StatusControl(
    int LinkId, int SetId, int PropertyId, int FolderId, int LocationKey, string Name, ControlEffectiveState State, IReadOnlyCollection<int> PlanningIds);

/// <summary>An area kind the set expects on the property, which the property does not have.</summary>
internal sealed record MissingArea(int SetId, int PropertyId, int FolderId, PropertyLocationKind Kind);

internal sealed record StatusProperty(int Id, string Name, string? Chr);

internal sealed record StatusInput(
    IReadOnlyList<StatusSet> Sets,
    IReadOnlyList<StatusControl> Controls,
    IReadOnlyList<ControlRound> Rounds,
    IReadOnlyDictionary<int, int> OpenFollowUpsByLinkId,
    IReadOnlyList<MissingArea> MissingAreas,
    IReadOnlyDictionary<int, StatusProperty> Properties,
    IReadOnlyDictionary<int, string> FolderNames,
    IReadOnlyDictionary<int, string> PlaceNames,
    DateTime Today,
    IReadOnlySet<int>? OfficeCaseIds = null);

/// <summary>
/// Groups rounds by set, property, group, area and control and counts them with the Compliance page's rule. Pure:
/// no database, no clock.
/// </summary>
internal static class ControlStatusAggregator
{
    internal const string NoFolderName = "Uden kontrolområde";

    // The Compliance page sorts names with OrdinalIgnoreCase; Status matches it.
    private static readonly StringComparer NameOrder = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Due = dated before today, or today and done (an open round dated today is not a failure until the day is
    /// over); the same rule as the report service's Aggregate.
    /// </summary>
    internal static bool IsDue(ControlRound round, DateTime today)
    {
        var deadline = round.Deadline.Date;
        return deadline < today.Date || (deadline == today.Date && round.Done);
    }

    /// <summary>
    /// Done counts only due rounds; a late round is done. OfficeDone counts the done ones whose case the office
    /// registered (<paramref name="officeCaseIds"/>; none when null).
    /// </summary>
    private static (int Done, int Due, int OfficeDone) Tally(IEnumerable<ControlRound> rounds, DateTime today,
        IReadOnlySet<int>? officeCaseIds = null)
    {
        int due = 0, done = 0, officeDone = 0;
        foreach (var round in rounds.Where(r => IsDue(r, today)))
        {
            due++;
            if (!round.Done) continue;
            done++;
            if (officeCaseIds?.Contains(round.MicrotingSdkCaseId) == true) officeDone++;
        }

        return (done, due, officeDone);
    }

    internal static ControlStatusNumbers Count(IEnumerable<ControlRound> rounds, DateTime today)
    {
        var (done, due, _) = Tally(rounds, today);
        return Numbers(done, due, 0, 0);
    }

    internal static IReadOnlyList<ControlStatusSetModel> Tree(StatusInput input)
    {
        var counted = CountPerControl(input);
        var controlsBySet = input.Controls.ToLookup(c => c.SetId);
        var missingBySet = input.MissingAreas.ToLookup(m => m.SetId);
        var result = new List<ControlStatusSetModel>();
        foreach (var set in input.Sets.OrderByDescending(s => s.IsLocked).ThenBy(s => s.Name, NameOrder).ThenBy(s => s.SetId))
        {
            var controls = controlsBySet[set.SetId].ToLookup(c => c.PropertyId);
            var missing = missingBySet[set.SetId].ToLookup(m => m.PropertyId);
            var properties = controls.Select(g => g.Key).Union(missing.Select(g => g.Key))
                .Select(id => PropertyModel(input, counted, id, controls[id], missing[id]))
                .OrderBy(p => p.Name, NameOrder)
                .ThenBy(p => p.Id)
                .ToList();
            result.Add(new ControlStatusSetModel
            {
                SetId = set.SetId, Name = set.Name, IsLocked = set.IsLocked,
                PropertyCount = properties.Count,
                Numbers = Sum(properties.Select(p => p.Numbers)),
                Properties = properties
            });
        }

        return result;
    }

    internal static IReadOnlyList<ControlStatusSetRowModel> Totals(StatusInput input) =>
        Tree(input).Select(s => new ControlStatusSetRowModel
        {
            SetId = s.SetId, Name = s.Name, IsLocked = s.IsLocked, PropertyCount = s.PropertyCount, Numbers = s.Numbers
        }).ToList();

    /// <summary>The numbers of each control, by link id; the control's own point counts once.</summary>
    private static Dictionary<int, ControlStatusNumbers> CountPerControl(StatusInput input)
    {
        // A planning id held by two controls goes to the first.
        var owner = new Dictionary<int, int>();
        foreach (var control in input.Controls)
            foreach (var planningId in control.PlanningIds)
                owner.TryAdd(planningId, control.LinkId);

        var byLink = input.Rounds
            .Select(r => (Round: r, Found: owner.TryGetValue(r.PlanningId, out var link), Link: link))
            .Where(x => x.Found)
            .ToLookup(x => x.Link, x => x.Round);

        return input.Controls.ToDictionary(c => c.LinkId, c =>
        {
            var (done, due, officeDone) = Tally(byLink[c.LinkId], input.Today, input.OfficeCaseIds);
            return Numbers(done, due, input.OpenFollowUpsByLinkId.GetValueOrDefault(c.LinkId), 1, officeDone);
        });
    }

    private static ControlStatusPropertyModel PropertyModel(
        StatusInput input, Dictionary<int, ControlStatusNumbers> counted, int propertyId,
        IEnumerable<StatusControl> controls, IEnumerable<MissingArea> missing)
    {
        var controlsByFolder = controls.ToLookup(c => c.FolderId);
        var missingByFolder = missing.ToLookup(m => m.FolderId);
        var groups = controlsByFolder.Select(g => g.Key).Union(missingByFolder.Select(g => g.Key))
            .Select(folderId => GroupModel(input, counted, folderId, controlsByFolder[folderId], missingByFolder[folderId]))
            .OrderBy(g => g.FolderId == 0)
            .ThenBy(g => g.Name, NameOrder)
            .ThenBy(g => g.FolderId)
            .ToList();
        var property = input.Properties.GetValueOrDefault(propertyId);
        return new ControlStatusPropertyModel
        {
            Id = propertyId, Name = property?.Name ?? "", Chr = property?.Chr,
            Numbers = Sum(groups.Select(g => g.Numbers)), Groups = groups
        };
    }

    private static ControlStatusGroupModel GroupModel(
        StatusInput input, Dictionary<int, ControlStatusNumbers> counted, int folderId,
        IEnumerable<StatusControl> controls, IEnumerable<MissingArea> missing)
    {
        var whole = controls.Where(c => c.LocationKey == 0).Select(c => ControlModel(counted, c))
            .OrderBy(c => c.Name, NameOrder).ThenBy(c => c.LinkId).ToList();
        var areas = controls.Where(c => c.LocationKey != 0)
            .GroupBy(c => c.LocationKey)
            .Select(g =>
            {
                var models = g.Select(c => ControlModel(counted, c)).OrderBy(c => c.Name, NameOrder).ToList();
                return new ControlStatusAreaModel
                {
                    PropertyLocationId = g.Key,
                    Name = input.PlaceNames.GetValueOrDefault(g.Key, ""),
                    Numbers = Sum(models.Select(c => c.Numbers)),
                    Controls = models
                };
            })
            .OrderBy(a => a.Name, NameOrder)
            .ThenBy(a => a.PropertyLocationId)
            .ToList();
        areas.AddRange(missing
            .OrderBy(m => m.Kind)
            .Select(m => new ControlStatusAreaModel { Name = KindName(m.Kind), Missing = true, Numbers = new ControlStatusNumbers() }));
        return new ControlStatusGroupModel
        {
            FolderId = folderId,
            Name = folderId == 0 ? NoFolderName : input.FolderNames.GetValueOrDefault(folderId, ""),
            Numbers = Sum(whole.Select(c => c.Numbers).Concat(areas.Select(a => a.Numbers))),
            Controls = whole,
            Areas = areas
        };
    }

    private static ControlStatusControlModel ControlModel(Dictionary<int, ControlStatusNumbers> counted, StatusControl c) =>
        new()
        {
            LinkId = c.LinkId, Name = c.Name,
            StateText = ControlEffectiveStateReader.Danish(c.State),
            Numbers = counted[c.LinkId]
        };

    private static string KindName(PropertyLocationKind kind) => kind switch
    {
        PropertyLocationKind.Stable => "Stald",
        PropertyLocationKind.Room => "Rum",
        PropertyLocationKind.Outdoor => "Udendørs",
        _ => kind.ToString()
    };

    /// <summary>Summed Done/Due, never an average of the children's percentages.</summary>
    private static ControlStatusNumbers Sum(IEnumerable<ControlStatusNumbers> parts)
    {
        int done = 0, due = 0, followUps = 0, points = 0, officeDone = 0;
        foreach (var n in parts)
        {
            done += n.Done;
            due += n.Due;
            followUps += n.OpenFollowUps;
            points += n.ControlPoints;
            officeDone += n.OfficeDone;
        }

        return Numbers(done, due, followUps, points, officeDone);
    }

    private static ControlStatusNumbers Numbers(int done, int due, int openFollowUps, int controlPoints,
        int officeDone = 0) => new()
    {
        Done = done, Due = due, NotDone = due - done, OfficeDone = officeDone, OpenFollowUps = openFollowUps,
        ControlPoints = controlPoints,
        Percent = due == 0 ? null : (int)Math.Round((decimal)done / due * 100, MidpointRounding.AwayFromZero)
    };
}
