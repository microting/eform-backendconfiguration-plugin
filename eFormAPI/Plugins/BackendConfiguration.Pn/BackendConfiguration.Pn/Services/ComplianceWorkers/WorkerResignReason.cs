namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

/// <summary>Ophør's "Årsag" (stored in WorkerProfile.ResignReason). Only <see cref="Other"/> carries a text.</summary>
public enum WorkerResignReason : short
{
    OwnRequest = 1,
    Dismissed = 2,
    SeasonEnded = 3,
    Retirement = 4,
    Other = 5
}
