using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace BoxieHub.Services.Family;

/// <summary>Immediately invalidates connected circuits when a parent enters listener mode.</summary>
public sealed class FamilySessionRevocation
{
    public event Action<string, string?>? Revoked;

    public void Revoke(string userId, string? securityStamp) => Revoked?.Invoke(userId, securityStamp);

    public static bool Matches(ClaimsPrincipal principal, string userId, string? stamp, IdentityOptions options) =>
        principal.FindFirstValue(options.ClaimsIdentity.UserIdClaimType) == userId &&
        principal.FindFirstValue(options.ClaimsIdentity.SecurityStampClaimType) == stamp;
}
