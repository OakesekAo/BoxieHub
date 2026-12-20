using BoxieHub.Components.Account;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace BoxieHub.Services.Family;

/// <summary>Old parent event handlers cannot run after a listener session revokes their circuit.</summary>
public sealed class RevokedCircuitHandler(AuthenticationStateProvider authentication) : CircuitHandler
{
    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
        Func<CircuitInboundActivityContext, Task> next) =>
        context => authentication is PersistingRevalidatingAuthenticationStateProvider { IsRevoked: true }
            ? Task.CompletedTask : next(context);
}
