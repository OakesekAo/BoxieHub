using System.Net;
using System.Text;
using System.Text.Json;
using BoxieHub.Models.BoxieCloud;
using BoxieHub.Services.BoxieCloud;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BoxieHub.Tests.Unit.Services;

public class AlbumCloudContractTests
{
    private static BoxieCloudClient Client(HttpMessageHandler handler, Mock<IS3StorageService> storage)
    {
        var auth = new Mock<IBoxieAuthService>();
        auth.Setup(a => a.GetAccessTokenAsync("test", "test", It.IsAny<CancellationToken>())).ReturnsAsync("test-token");
        return new BoxieCloudClient(new HttpClient(handler), auth.Object, storage.Object, NullLogger<BoxieCloudClient>.Instance);
    }

    [Fact]
    public async Task StagingPostsForAFileThenUploadsSignedFieldsWithoutPatchingATonie()
    {
        var storage = new Mock<IS3StorageService>();
        var calls = 0;
        using var handler = new Handler(request =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v2/file", request.RequestUri!.AbsolutePath);
            Assert.Equal("test-token", request.Headers.Authorization!.Parameter);
            return Task.FromResult(Response("""{"fileId":"staged","request":{"url":"https://storage.example.invalid","fields":{"key":"key","x-amz-algorithm":"algorithm","x-amz-credential":"credential","x-amz-date":"date","policy":"policy","x-amz-signature":"signature","x-amz-security-token":"session"}}}"""));
        });
        using var audio = new MemoryStream([1, 2, 3]);
        storage.Setup(s => s.UploadFileAsync("https://storage.example.invalid",
            It.Is<Dictionary<string, string>>(d => d.Count == 7 && d["x-amz-security-token"] == "session"),
            "staged", audio, It.IsAny<CancellationToken>())).ReturnsAsync("staged");
        Assert.Equal("staged", await Client(handler, storage).StageAudioAsync("test", "test", audio));
        storage.VerifyAll();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task PatchPreservesOrderedFileReferencesAndUsesCloudAssignedChapterIds()
    {
        using var handler = new Handler(async request =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            Assert.Equal("/v2/households/home/creativetonies/tonie", request.RequestUri!.AbsolutePath);
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal(new[] { "old-file", "first-file", "second-file" },
                body.RootElement.GetProperty("chapters").EnumerateArray().Select(c => c.GetProperty("file").GetString()));
            return Response("""{"id":"tonie","householdId":"home","name":"Bear","imageUrl":"","chapters":[{"id":"old","title":"Old","file":"old-file"},{"id":"server-1","title":"First","file":"first-file"},{"id":"server-2","title":"Second","file":"second-file"}]}""");
        });
        var client = Client(handler, new());
        var result = await client.PatchCreativeTonieAsync("test", "test", "home", "tonie", "Bear",
            [new() { Id = "old", Title = "Old", File = "old-file" }, new() { Id = "local-1", Title = "First", File = "first-file" },
             new() { Id = "local-2", Title = "Second", File = "second-file" }]);
        Assert.Equal(new[] { "old", "server-1", "server-2" }, result.Chapters!.Select(c => c.Id));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{not-json")]
    [InlineData("{}")]
    public async Task MalformedPatchResponsesAreRejected(string body)
    {
        using var handler = new Handler(_ => Task.FromResult(Response(body)));
        await Assert.ThrowsAnyAsync<Exception>(() => Client(handler, new()).PatchCreativeTonieAsync(
            "test", "test", "home", "tonie", "Bear", [new() { Id = "local", Title = "Track", File = "file" }]));
    }

    private static HttpResponseMessage Response(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request);
    }
}
