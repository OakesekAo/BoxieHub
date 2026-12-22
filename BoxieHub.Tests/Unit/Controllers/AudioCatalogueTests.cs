using BoxieHub.Controllers;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using NUnit.Framework;

namespace BoxieHub.Tests.Unit.Controllers;

public class AudioCatalogueTests
{
    private ApplicationDbContext db = null!;
    private AudioCatalogueController controller = null!;
    private readonly Guid fileId = Guid.NewGuid();
    private const string Token = "disposable-integration-token-for-unit-tests";

    [SetUp]
    public async Task Setup()
    {
        db = new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.MediaLibraryItems.AddRange(
            new MediaLibraryItem { Id = 1, UserId = "parent", Title = "Story", ContentType = "audio/mpeg",
                FileSizeBytes = 3, FileUpload = new FileUpload { Id = fileId, Data = [1, 2, 3], ContentType = "audio/mpeg" } },
            new MediaLibraryItem { Id = 2, UserId = "other", Title = "Private", ContentType = "audio/mpeg" },
            new MediaLibraryItem { Id = 3, UserId = "parent", Title = "Cover", ContentType = "image/png" });
        await db.SaveChangesAsync();
        Configure("parent", Token);
    }

    private void Configure(string? owner, string? secret)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["AudioCatalogue:OwnerId"] = owner, ["AudioCatalogue:Token"] = secret }).Build();
        controller = new(db, config, Mock.Of<IFileStorageService>())
            { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        controller.Request.Headers.Authorization = "Bearer " + Token;
    }

    [TearDown]
    public void Cleanup() => db.Dispose();

    [TestCase(null, Token)]
    [TestCase("parent", null)]
    [TestCase("parent", "short")]
    public async Task UnconfiguredBridgeFailsClosed(string? owner, string? token)
    {
        Configure(owner, token);
        Assert.That(await controller.List(), Is.TypeOf<UnauthorizedResult>());
        Assert.That(await controller.Read(1), Is.TypeOf<UnauthorizedResult>());
    }

    [Test]
    public async Task BrowserIdentityCannotReplaceToken()
    {
        controller.Request.Headers.Authorization = "Bearer incorrect";
        Assert.That(await controller.List(), Is.TypeOf<UnauthorizedResult>());
        Assert.That(await controller.Read(1), Is.TypeOf<UnauthorizedResult>());
    }

    [Test]
    public async Task MetadataIsOwnerScopedAndExcludesAudioBytes()
    {
        var result = (OkObjectResult)await controller.List();
        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        Assert.That(json, Does.Contain("Story").And.Not.Contain("Private").And.Not.Contain("Cover").And.Not.Contain("Data"));
        Assert.That(((OkObjectResult)await controller.List(1)).Value!.ToString(), Does.Not.Contain("Story"));
        Assert.That(await controller.List(-1), Is.TypeOf<BadRequestResult>());
    }

    [Test]
    public async Task DirectReadRequiresOwnerAndReviewedRevision()
    {
        Assert.That(await controller.Read(1), Is.TypeOf<StatusCodeResult>()
            .With.Property("StatusCode").EqualTo(412));
        controller.Request.Headers.IfMatch = $"\"{fileId:N}\"";
        Assert.That(await controller.Read(2), Is.TypeOf<NotFoundResult>());
        Assert.That(await controller.Read(3), Is.TypeOf<NotFoundResult>());
        var result = (FileContentResult)await controller.Read(1);
        Assert.That(result.FileContents, Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(result.EnableRangeProcessing, Is.True);
        Assert.That(controller.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));
        var item = await db.MediaLibraryItems.FindAsync(1);
        var replacement = new FileUpload { Id = Guid.NewGuid(), Data = [4, 5, 6], ContentType = "audio/mpeg" };
        db.FileUploads.Add(replacement);
        item!.FileUploadId = replacement.Id;
        await db.SaveChangesAsync();
        Assert.That(await controller.Read(1), Is.TypeOf<StatusCodeResult>()
            .With.Property("StatusCode").EqualTo(412));
    }
}
