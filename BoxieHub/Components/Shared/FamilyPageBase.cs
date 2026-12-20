using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace BoxieHub.Components.Shared;

public abstract class FamilyPageBase : ComponentBase
{
    [Inject] protected AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] protected ILoggerFactory LoggerFactory { get; set; } = null!;
    protected string UserId { get; private set; } = "";
    protected string? Error { get; set; }
    protected string? Notice { get; set; }
    protected bool Loading { get; set; } = true;
    protected bool Busy { get; set; }
    protected int? ListeningProfileId { get; private set; }

    protected override async Task OnParametersSetAsync()
    {
        Loading = true;
        Error = null;
        await RunAsync(async () =>
        {
            var principal = (await Authentication.GetAuthenticationStateAsync()).User;
            UserId = principal.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? throw new BoxieHub.Services.WorkflowException("Sign in to continue.");
            var listener = principal.FindFirstValue(BoxieHub.Services.Family.FamilyAuthorization.ProfileClaim);
            if (listener != null && !int.TryParse(listener, out _))
                throw new BoxieHub.Services.WorkflowException("This listening session is invalid. Ask a parent to sign in again.");
            ListeningProfileId = int.TryParse(listener, out var profileId) ? profileId : null;
            await LoadAsync();
        });
        Loading = false;
    }

    protected abstract Task LoadAsync();
    protected void RequireListeningProfile(int profileId)
    {
        if (ListeningProfileId.HasValue && ListeningProfileId != profileId)
            throw new BoxieHub.Services.WorkflowException("This listener does not have access to that profile.");
    }

    protected async Task RunAsync(Func<Task> action)
    {
        if (Busy) return;
        Busy = true;
        Error = null;
        Notice = null;
        try
        {
            if ((await Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated != true)
                throw new BoxieHub.Services.WorkflowException("Sign in to continue.");
            await action();
        }
        catch (BoxieHub.Services.WorkflowException ex) { Error = ex.Message; }
        catch (Exception ex)
        {
            var reference = Guid.NewGuid().ToString("N")[..8];
            LoggerFactory.CreateLogger(GetType()).LogError(ex, "Workflow failed. Reference {Reference}", reference);
            Error = $"Something went wrong. Try again. Support reference: {reference}";
        }
        finally { Busy = false; }
    }
}
