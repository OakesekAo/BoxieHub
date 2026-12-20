using System.Net;
using System.Text;
using BoxieHub.Services.BoxieCloud;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoxieHub.Tests.Unit.Services;

public class BoxieAuthServiceTests
{
    [Theory]
    [InlineData(1, 0.9)]
    [InlineData(60, 54)]
    [InlineData(299, 269.1)]
    [InlineData(300, 270)]
    [InlineData(3600, 3300)]
    public async Task ValidToken_IsReusedOnlyUntilItsSafetyDeadline(int lifetime, double reuseSeconds)
    {
        var clock = new TestTimeProvider();
        using var handler = new TokenHandler($$"""{"access_token":"valid","expires_in":{{lifetime}},"token_type":"Bearer"}""");
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new BoxieAuthService(client, cache, NullLogger<BoxieAuthService>.Instance, clock);

        Assert.Equal("valid", await service.GetAccessTokenAsync("owner@example.invalid", "password"));
        clock.Advance(TimeSpan.FromSeconds(reuseSeconds) - TimeSpan.FromMilliseconds(1));
        Assert.Equal("valid", await service.GetAccessTokenAsync("owner@example.invalid", "password"));
        Assert.Equal(1, handler.Requests);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await service.GetAccessTokenAsync("owner@example.invalid", "password");
        Assert.Equal(2, handler.Requests);
        clock.Advance(TimeSpan.FromSeconds(lifetime));
        await service.GetAccessTokenAsync("owner@example.invalid", "password");
        Assert.Equal(3, handler.Requests);
    }

    [Theory]
    [InlineData("""{"access_token":"secret","token_type":"Bearer"}""")]
    [InlineData("""{"access_token":"secret","expires_in":0,"token_type":"Bearer"}""")]
    [InlineData("""{"access_token":"secret","expires_in":-1,"token_type":"Bearer"}""")]
    [InlineData("""{"access_token":"secret","expires_in":"invalid","token_type":"Bearer"}""")]
    [InlineData("""{"access_token":"secret","expires_in":null,"token_type":"Bearer"}""")]
    [InlineData("""{"access_token":"","expires_in":300,"token_type":"Bearer"}""")]
    [InlineData("""{"expires_in":300,"token_type":"Bearer"}""")]
    [InlineData("null")]
    [InlineData("not-json-secret")]
    public async Task InvalidResponse_IsRejectedWithoutCachingOrExposingResponse(string json)
    {
        using var handler = new TokenHandler(json);
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new BoxieAuthService(client, cache, NullLogger<BoxieAuthService>.Instance);

        for (var i = 0; i < 2; i++)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.GetAccessTokenAsync("owner@example.invalid", "password"));
            Assert.DoesNotContain("secret", error.ToString());
        }
        Assert.Equal(2, handler.Requests);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ValidateCredentialsAsync("owner@example.invalid", "password"));
    }

    [Fact]
    public async Task Invalidation_RemovesReusableToken()
    {
        using var handler = new TokenHandler("""{"access_token":"valid","expires_in":300,"token_type":"Bearer"}""");
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new BoxieAuthService(client, cache, NullLogger<BoxieAuthService>.Instance);
        await service.GetAccessTokenAsync("owner@example.invalid", "password");
        await service.InvalidateTokenAsync("owner@example.invalid");
        await service.GetAccessTokenAsync("owner@example.invalid", "password");
        Assert.Equal(2, handler.Requests);
    }

    [Theory]
    [InlineData(30, 240)]
    [InlineData(275, 0)]
    public async Task RequestTime_DoesNotExtendCacheLifetime(int requestSeconds, int reuseSeconds)
    {
        var clock = new TestTimeProvider();
        using var handler = new TokenHandler("""{"access_token":"valid","expires_in":300,"token_type":"Bearer"}""",
            () => clock.Advance(TimeSpan.FromSeconds(requestSeconds)));
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new BoxieAuthService(client, cache, NullLogger<BoxieAuthService>.Instance, clock);
        await service.GetAccessTokenAsync("owner@example.invalid", "password");
        clock.Advance(TimeSpan.FromSeconds(reuseSeconds));
        await service.GetAccessTokenAsync("owner@example.invalid", "password");
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task TokenExpiredDuringRequest_IsRejected()
    {
        var clock = new TestTimeProvider();
        using var handler = new TokenHandler("""{"access_token":"valid","expires_in":300,"token_type":"Bearer"}""",
            () => clock.Advance(TimeSpan.FromSeconds(300)));
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new BoxieAuthService(client, cache, NullLogger<BoxieAuthService>.Instance, clock);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAccessTokenAsync("owner@example.invalid", "password"));
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class TokenHandler(string json, Action? onRequest = null) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            onRequest?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
