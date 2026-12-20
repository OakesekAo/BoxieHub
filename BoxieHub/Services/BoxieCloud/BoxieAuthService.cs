using System.Text.Json;
using System.Net.Http.Json;
using BoxieHub.Models.BoxieCloud;
using Microsoft.Extensions.Caching.Memory;

namespace BoxieHub.Services.BoxieCloud;

/// <summary>
/// Handles OAuth authentication with Tonie Cloud
/// Manages token lifecycle and in-memory caching with expiry tracking
/// </summary>
public class BoxieAuthService : IBoxieAuthService
{
    private readonly HttpClient _httpClient;
    private readonly IMemoryCache _cache;
    private readonly ILogger<BoxieAuthService> _logger;
    private readonly TimeProvider _timeProvider;
    private sealed record CachedToken(string Value, DateTimeOffset ReuseUntil);
    
    private const string TOKEN_ENDPOINT = "https://login.tonies.com/auth/realms/tonies/protocol/openid-connect/token";
    private const string CLIENT_ID = "my-tonies";
    
    public BoxieAuthService(
        HttpClient httpClient, 
        IMemoryCache cache,
        ILogger<BoxieAuthService> logger,
        TimeProvider? timeProvider = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }
    
    /// <summary>
    /// Get access token for user (cached or fresh)
    /// </summary>
    public async Task<string> GetAccessTokenAsync(string username, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(username))
            throw new ArgumentException("Username is required", nameof(username));
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password is required", nameof(password));
        
        var cacheKey = $"tonie_token_{username}";
        if (_cache.TryGetValue(cacheKey, out CachedToken? cached) &&
            cached != null && _timeProvider.GetUtcNow() < cached.ReuseUntil)
        {
            return cached.Value;
        }

        // Start the lifetime before the HTTP request so network time cannot extend it.
        var requestedAt = _timeProvider.GetUtcNow();
        var tokenResponse = await RequestTokenAsync(username, password, ct);
        var lifetime = TimeSpan.FromSeconds(tokenResponse.ExpiresIn);
        var expiresAt = requestedAt + lifetime;
        if (_timeProvider.GetUtcNow() >= expiresAt)
            throw new InvalidOperationException("Tonie Cloud returned a token that expired during authentication. Please try again.");

        // Reserve 10% for short tokens, capped at five minutes for longer tokens.
        var buffer = TimeSpan.FromSeconds(Math.Min(300, tokenResponse.ExpiresIn * 0.1));
        var reuseUntil = expiresAt - buffer;
        if (_timeProvider.GetUtcNow() < reuseUntil)
            _cache.Set(cacheKey, new CachedToken(tokenResponse.AccessToken, reuseUntil), reuseUntil);

        _logger.LogInformation("OAuth token received with lifetime {LifetimeSeconds}s", tokenResponse.ExpiresIn);
        return tokenResponse.AccessToken;
    }
    
    /// <summary>
    /// Request OAuth token from Tonie Cloud
    /// </summary>
    public async Task ValidateCredentialsAsync(string username, string password, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        await RequestTokenAsync(username, password, ct);
    }

    private async Task<TonieTokenResponse> RequestTokenAsync(string username, string password, CancellationToken ct)
    {
        _logger.LogInformation("Requesting token with client_id: {ClientId}", CLIENT_ID);
        
        using var request = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = username,
            ["password"] = password,
            ["client_id"] = CLIENT_ID
        });
        
        try
        {
            using var response = await _httpClient.PostAsync(TOKEN_ENDPOINT, request, ct);
            
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("OAuth token request failed with status {StatusCode}", response.StatusCode);
                response.EnsureSuccessStatusCode(); // Will throw with details
            }
            
            var tokenResponse = await response.Content.ReadFromJsonAsync<TonieTokenResponse>(cancellationToken: ct);
            if (tokenResponse == null || string.IsNullOrWhiteSpace(tokenResponse.AccessToken) || tokenResponse.ExpiresIn <= 0)
                throw new InvalidOperationException("Tonie Cloud returned an invalid token response.");
            return tokenResponse;
        }
        catch (JsonException)
        {
            // Do not include the response body or parser diagnostics: they may contain tokens.
            _logger.LogWarning("OAuth token response was malformed");
            throw new InvalidOperationException("Tonie Cloud returned an invalid token response.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Failed to request OAuth token for {Username}", username);
            throw new InvalidOperationException("Failed to authenticate with Tonie Cloud. Check username and password.", ex);
        }
    }
    
    /// <summary>
    /// Invalidate cached token (e.g., on logout or error)
    /// </summary>
    public Task InvalidateTokenAsync(string username, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(username))
            throw new ArgumentException("Username is required", nameof(username));
        
        var cacheKey = $"tonie_token_{username}";
        _cache.Remove(cacheKey);
        _logger.LogInformation("Token invalidated for {Username}", username);
        
        return Task.CompletedTask;
    }
}
