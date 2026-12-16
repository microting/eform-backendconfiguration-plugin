namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Threading.Tasks;
using global::Grpc.Core;

/// <summary>Resolves the caller of a request as an <see cref="AdhocActor"/> (spec §6.1), once, at the edge.</summary>
public interface IAdhocActorResolver
{
    /// <summary>The web user of the current REST request. Never throws for "no role": that is the access filter's job.</summary>
    Task<AdhocActor> ResolveWebAsync();

    /// <summary>
    /// The worker of the current gRPC call. Throws <see cref="RpcException"/> (Unauthenticated) when the caller has no
    /// resolvable SDK site, with the same detail as before M6.
    /// </summary>
    Task<AdhocActor> ResolveGrpcAsync(ServerCallContext context);
}
