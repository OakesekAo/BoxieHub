using System.Security.Claims;
using Bunit;
using BoxieHub.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoxieHub.Tests.Component.Albums;

public class SessionGuardTests : TestContext
{
    [Fact]
    public void ListenerSelectionLetsItsFullPageFormInstallTheNewCookie()
    {
        var provider = new MutableAuthentication();
        Services.AddSingleton<AuthenticationStateProvider>(provider);
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/family");
        RenderComponent<SessionGuard>();
        provider.Revoke();
        Assert.EndsWith("/family", navigation.Uri);
    }

    [Fact]
    public void RevokedInteractiveSessionNavigatesAwayFromStaticParentControls()
    {
        var provider = new MutableAuthentication();
        Services.AddSingleton<AuthenticationStateProvider>(provider);
        var component = RenderComponent<SessionGuard>();
        provider.Revoke();
        component.WaitForAssertion(() => Assert.EndsWith("/Account/Login", Services.GetRequiredService<NavigationManager>().Uri));
    }

    private sealed class MutableAuthentication : AuthenticationStateProvider
    {
        private AuthenticationState state = new(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "parent")], "test")));
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(state);
        public void Revoke()
        {
            state = new(new ClaimsPrincipal(new ClaimsIdentity()));
            NotifyAuthenticationStateChanged(Task.FromResult(state));
        }
    }
}
