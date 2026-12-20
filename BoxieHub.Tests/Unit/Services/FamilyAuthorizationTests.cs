using System.Security.Claims;
using BoxieHub.Services.Family;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoxieHub.Tests.Unit.Services;

public class FamilyAuthorizationTests
{
    private static ClaimsPrincipal Principal(bool child) => new(new ClaimsIdentity(child
        ? [new Claim(ClaimTypes.NameIdentifier, "parent"), new Claim(FamilyAuthorization.ProfileClaim, "1")]
        : [new Claim(ClaimTypes.NameIdentifier, "parent")], "test"));

    [Fact]
    public async Task ListenerCookieCannotAuthorizeParentControls()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddFamilyAuthorization();
        using var provider = services.BuildServiceProvider();
        var auth = provider.GetRequiredService<IAuthorizationService>();
        Assert.True((await auth.AuthorizeAsync(Principal(false), null, FamilyAuthorization.ParentPolicy)).Succeeded);
        Assert.False((await auth.AuthorizeAsync(Principal(true), null, FamilyAuthorization.ParentPolicy)).Succeeded);
        Assert.True((await auth.AuthorizeAsync(Principal(true), null, FamilyAuthorization.ListeningPolicy)).Succeeded);
    }

    [Fact]
    public async Task IdentityCookieRenewalCannotRemoveListenerRestriction()
    {
        var services = new ServiceCollection().AddLogging();
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, o =>
            o.Events.OnValidatePrincipal = context =>
            {
                context.ReplacePrincipal(Principal(false));
                context.ShouldRenew = true;
                return Task.CompletedTask;
            });
        services.AddFamilyAuthorization();
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var scheme = new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(CookieAuthenticationHandler));
        var ticket = new AuthenticationTicket(Principal(true), IdentityConstants.ApplicationScheme);
        var context = new CookieValidatePrincipalContext(new DefaultHttpContext(), scheme, options, ticket);
        await options.Events.OnValidatePrincipal(context);
        Assert.Equal("1", context.Principal!.FindFirstValue(FamilyAuthorization.ProfileClaim));
        Assert.True(context.ShouldRenew);
    }
}
