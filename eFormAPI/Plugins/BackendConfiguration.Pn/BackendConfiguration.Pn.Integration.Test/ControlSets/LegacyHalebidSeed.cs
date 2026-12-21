#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

/// <summary>What <see cref="SharedAreasTestBase.SeedLegacyHalebidAsync"/> made: the legacy Halebid flow on one property.</summary>
public sealed record LegacyHalebidSeed(int PropertyId, int AreaId, int AreaRuleId, int EformId, int SiteId, int CaseId);
