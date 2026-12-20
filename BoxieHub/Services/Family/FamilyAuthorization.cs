using System.Security.Claims;
using BoxieHub.Data;
using BoxieHub.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BoxieHub.Services.Family;

public static class FamilyAuthorization
{
    public const string ProfileClaim = "boxiehub:listener";
    public const string ParentPolicy = "ParentOnly";
    public const string ListeningPolicy = "FamilyListening";
    public const string ChildPolicy = "ChildListening";

    public static void AddFamilyAuthorization(this IServiceCollection services)
    {
        services.AddSingleton<FamilySessionRevocation>();
        services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, RevokedCircuitHandler>();
        // Reject old cookies on their next HTTP request as well as revoking live
        // circuits. The new listener cookie receives the updated persisted stamp.
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
        services.AddAuthorization(options =>
        {
            var parent = new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
                .RequireAssertion(c => !c.User.HasClaim(c => c.Type == ProfileClaim)).Build();
            options.DefaultPolicy = parent;
            options.AddPolicy(ParentPolicy, parent);
            options.AddPolicy(ListeningPolicy, p => p.RequireAuthenticatedUser());
            options.AddPolicy(ChildPolicy, p => p.RequireAuthenticatedUser().RequireClaim(ProfileClaim));
        });
        // Identity periodically renews the principal. Preserve the restriction when
        // its security-stamp validator replaces the principal during cookie renewal.
        services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
        {
            var validate = options.Events.OnValidatePrincipal;
            options.Events.OnValidatePrincipal = async context =>
            {
                var listener = context.Principal?.FindFirstValue(ProfileClaim);
                await validate(context);
                if (listener != null && context.Principal?.Identity is ClaimsIdentity identity &&
                    identity.IsAuthenticated && !identity.HasClaim(c => c.Type == ProfileClaim))
                    identity.AddClaim(new Claim(ProfileClaim, listener));
            };
        });
    }

    public static void MapFamilyEndpoints(this WebApplication app)
    {
        app.MapPost("/family/select", async (HttpContext context, IAntiforgery antiforgery,
            IDbContextFactory<ApplicationDbContext> factory, SignInManager<ApplicationUser> signIn,
            FamilySessionRevocation revocation) =>
        {
            await antiforgery.ValidateRequestAsync(context);
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            if (!int.TryParse(form["profileId"], out var id)) return Results.BadRequest();
            var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            await using var db = await factory.CreateDbContextAsync(context.RequestAborted);
            if (!await db.FamilyProfiles.AnyAsync(p => p.Id == id && p.UserId == userId, context.RequestAborted))
                return Results.NotFound();
            var user = await signIn.UserManager.GetUserAsync(context.User);
            if (user == null) return Results.Unauthorized();
            var current = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
            var oldStamp = await signIn.UserManager.GetSecurityStampAsync(user);
            var changed = await signIn.UserManager.UpdateSecurityStampAsync(user);
            if (!changed.Succeeded) return Results.Problem("Could not start a listening session.");
            revocation.Revoke(user.Id, oldStamp);
            await signIn.SignInWithClaimsAsync(user,
                new AuthenticationProperties { IsPersistent = current.Properties?.IsPersistent ?? false },
                [new Claim(ProfileClaim, id.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
            return Results.LocalRedirect($"/family/{id}");
        }).RequireAuthorization(ParentPolicy);
    }
}
