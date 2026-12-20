using BoxieHub.Components;
using BoxieHub.Components.Account;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.HttpOverrides;
using BoxieHub.Services.Family;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityUserAccessor>();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, PersistingRevalidatingAuthenticationStateProvider>();
// Add Data Protection (same as Identity uses)
builder.Services.AddDataProtection()
    .SetApplicationName("BoxieHub")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BoxieHub",
        "DataProtectionKeys")));

// Register credential encryption service
builder.Services.AddScoped<ICredentialEncryptionService, CredentialEncryptionService>();
builder.Services.AddScoped<ITonieCredentialService, TonieCredentialService>();

builder.Services.AddControllers();
builder.Services.AddHttpClient();
builder.Services.AddAuthorization();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Only the local reverse proxy is trusted; direct backend access is loopback-only.
});

// Register BoxieCloud services (C# Tonie Cloud implementation)
builder.Services.AddBoxieCloudServices(builder.Configuration);
builder.Services.AddScoped<BoxieHub.Services.Albums.IAlbumService, BoxieHub.Services.Albums.AlbumService>();
builder.Services.AddScoped<BoxieHub.Services.Albums.IAlbumUploadService, BoxieHub.Services.Albums.AlbumUploadService>();
builder.Services.AddScoped<BoxieHub.Services.Family.IFamilyService, BoxieHub.Services.Family.FamilyService>();
builder.Services.AddHostedService<BoxieHub.Services.Albums.AlbumUploadProcessor>();
builder.Services.AddScoped<BoxieHub.Services.Albums.IFolderAlbumImportService, BoxieHub.Services.Albums.FolderAlbumImportService>();

builder.Services.AddOutputCache();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

var connectionString = builder.Configuration.GetConnectionString("DBConnection") ?? throw new InvalidOperationException("Connection string 'DBConnection' not found.");
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddIdentityCore<ApplicationUser>(options => options.SignIn.RequireConfirmedAccount = true)
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddClaimsPrincipalFactory<CustomUserClaimsPrincipalFactory>()
    .AddSignInManager()
    .AddDefaultTokenProviders();
builder.Services.AddFamilyAuthorization();

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

var app = builder.Build();

if (builder.Configuration.GetValue<bool>("migrate"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
    return;
}

app.UseForwardedHeaders();
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/" && context.User.FindFirst(FamilyAuthorization.ProfileClaim)?.Value is string profile)
    {
        context.Response.Redirect($"/family/{Uri.EscapeDataString(profile)}");
        return;
    }
    await next(context);
});
app.UseAuthorization();
app.UseAntiforgery();

app.UseOutputCache();

// Serve framework assets, including the Blazor runtime, from the publish manifest.
app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(BoxieHub.Client._Imports).Assembly);

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();
app.MapFamilyEndpoints();

app.MapControllers().RequireAuthorization();
app.MapGet("/healthz", async (IDbContextFactory<ApplicationDbContext> factory) =>
{
    await using var db = await factory.CreateDbContextAsync();
    return await db.Database.CanConnectAsync() ? Results.Ok(new { status = "ok" }) : Results.StatusCode(503);
}).AllowAnonymous();

app.Run();
