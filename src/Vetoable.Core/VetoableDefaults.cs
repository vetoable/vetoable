using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable;

/// <summary>
/// The defaults the one line brought (ADR 0011 §3), for code that reads the registrations before the app is built. Plumbing between
/// an adapter (which registers it) and <c>Vetoable.Mcp</c> (which reads it at registration); not for apps (ADR 0031 §2).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class VetoableDefaults(AgentProfile? profile, ServiceDescriptor authorizer)
{
    /// <summary>The profile every agent gets when no profile is declared and the default authorizer is in use.</summary>
    public AgentProfile? ProfileIfDefaultAuthorizer(IServiceCollection services) =>
        profile is not null && ReferenceEquals(services.LastOrDefault(d => d.ServiceType == typeof(IVetoableAuthorizer)), authorizer) ? profile : null;
}
