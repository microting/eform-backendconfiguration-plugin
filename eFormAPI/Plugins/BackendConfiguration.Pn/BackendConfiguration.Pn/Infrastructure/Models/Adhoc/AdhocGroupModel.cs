#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System.Collections.Generic;

/// <summary>GET groups?propertyId (spec §17.1): a worker group with its live members on the property.</summary>
public class AdhocGroupModel
{
    /// <summary>SDK Tags.Id.</summary>
    public int Id { get; set; }

    public string Name { get; set; } = "";

    /// <summary>The group's live members linked to the property, ascending.</summary>
    public List<int> MemberSiteIds { get; set; } = [];
}
