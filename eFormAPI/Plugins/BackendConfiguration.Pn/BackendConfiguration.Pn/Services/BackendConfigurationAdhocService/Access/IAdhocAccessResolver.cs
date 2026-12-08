namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Threading;
using System.Threading.Tasks;

/// <summary>Turns an actor into its roles per property (spec §6.2). Scoped; cached per actor instance.</summary>
public interface IAdhocAccessResolver
{
    Task<AdhocAccess> ResolveAsync(AdhocActor actor, CancellationToken ct = default);
}
