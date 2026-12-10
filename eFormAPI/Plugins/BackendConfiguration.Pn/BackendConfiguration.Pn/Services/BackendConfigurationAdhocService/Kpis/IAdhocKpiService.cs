#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;

using System;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;

public interface IAdhocKpiService
{
    /// <summary>
    /// The key figures for the caller's leader scope, or one property in it. <paramref name="from"/> and
    /// <paramref name="to"/> are tenant-local and inclusive (default: the 8 ISO weeks ending with today's).
    /// </summary>
    /// <exception cref="AdhocTaskUnauthorizedException">Not a leader anywhere, or the property is outside the scope.</exception>
    /// <exception cref="ArgumentException"><paramref name="from"/> is after <paramref name="to"/>, or the period spans more than 53 weeks.</exception>
    Task<AdhocKpisModel> GetKpis(AdhocActor actor, DateOnly? from, DateOnly? to, int? propertyId);
}
