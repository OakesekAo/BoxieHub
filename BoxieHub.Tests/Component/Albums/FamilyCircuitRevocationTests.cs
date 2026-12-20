using System.Security.Claims;
using Bunit;
using BoxieHub.Services.Family;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoxieHub.Tests.Component.Albums;

public class FamilyCircuitRevocationTests : TestContext
{
    [Fact]
    public async Task RevocationSignsOutOnlyMatchingConnectedCircuitsAndUnsubscribesOnDispose()
    {
        Services.AddLogging();
        Services.AddRazorComponents();
        var registry = new FamilySessionRevocation();
        var identityOptions = new IdentityOptions();
        var type = typeof(FamilyAuthorization).Assembly.GetType(
            "BoxieHub.Components.Account.PersistingRevalidatingAuthenticationStateProvider", true)!;
        using var provider = (RevalidatingServerAuthenticationStateProvider)Activator.CreateInstance(type,
            Services.GetRequiredService<ILoggerFactory>(),
            Services.GetRequiredService<IServiceScopeFactory>(),
            Services.GetRequiredService<PersistentComponentState>(), Options.Create(identityOptions), registry)!;
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(identityOptions.ClaimsIdentity.UserIdClaimType, "parent"),
            new Claim(identityOptions.ClaimsIdentity.SecurityStampClaimType, "old-stamp")], "test"));
        provider.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        var calls = 0;
        var inbound = new RevokedCircuitHandler(provider).CreateInboundActivityHandler(_ =>
        {
            calls++;
            return Task.CompletedTask;
        });
        await inbound(null!);
        registry.Revoke("other-parent", "old-stamp");
        registry.Revoke("parent", "different-stamp");
        Assert.True((await provider.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
        registry.Revoke("parent", "old-stamp");
        Assert.False((await provider.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
        await inbound(null!);
        Assert.Equal(1, calls);
        provider.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        ((IDisposable)provider).Dispose();
        registry.Revoke("parent", "old-stamp");
        Assert.True((await provider.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
    }
}
