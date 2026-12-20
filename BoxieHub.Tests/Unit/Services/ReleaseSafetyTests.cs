using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services;
using BoxieHub.Services.Storage;
using BoxieHub.Services.Tonie;
using BoxieHub.Services.BoxieCloud;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using System.Net;

namespace BoxieHub.Tests.Unit.Services;

public class ReleaseSafetyTests
{
    [Fact]
    public async Task FreshCredentialValidation_RejectsWrongPasswordEvenWithCachedToken()
    {
        using var handler = new TokenHandler();
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new BoxieAuthService(client, cache, NullLogger<BoxieAuthService>.Instance);
        Assert.Equal("cached", await service.GetAccessTokenAsync("owner@example.invalid", "correct"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ValidateCredentialsAsync("owner@example.invalid", "wrong"));
        Assert.Equal(2, handler.Requests);
    }

    private sealed class TokenHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(Requests == 1
                ? new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent(
                        "{\"access_token\":\"cached\",\"expires_in\":3600,\"token_type\":\"Bearer\"}", System.Text.Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("invalid credentials") });
        }
    }

    private static IDbContextFactory<ApplicationDbContext> Factory()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var factory = new Mock<IDbContextFactory<ApplicationDbContext>>();
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new ApplicationDbContext(options));
        return factory.Object;
    }

    [Fact]
    public async Task UploadProgressQuery_OnlyReturnsTheOwnersJob()
    {
        var factory = Factory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.MediaLibraryItems.Add(new MediaLibraryItem { Id = 1, UserId = "alice", Title = "Private" });
            db.TonieUploadJobs.Add(new TonieUploadJob { Id = 1, MediaLibraryItemId = 1,
                UserId = "alice", HouseholdId = "home", TonieId = "tonie" });
            await db.SaveChangesAsync();
        }
        var service = new TonieUploadJobService(factory, NullLogger<TonieUploadJobService>.Instance);
        Assert.Null(await service.GetUserJobByIdAsync(1, "bob"));
        Assert.NotNull(await service.GetUserJobByIdAsync(1, "alice"));
    }

    [Fact]
    public async Task Restart_DoesNotRepeatCompletedOrUncertainCloudUploads()
    {
        var factory = Factory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.TonieUploadJobs.AddRange(
                new TonieUploadJob { Id = 1, UserId = "owner", HouseholdId = "home",
                    TonieId = "tonie", StatusEnum = TonieUploadJobStatus.Refreshing },
                new TonieUploadJob { Id = 2, UserId = "owner", HouseholdId = "home",
                    TonieId = "tonie", StatusEnum = TonieUploadJobStatus.Uploading });
            await db.SaveChangesAsync();
        }
        var tonies = new Mock<ITonieService>(MockBehavior.Strict);
        var jobs = new Mock<ITonieUploadJobService>(MockBehavior.Strict);
        using var services = new ServiceCollection()
            .AddSingleton(factory).AddSingleton(jobs.Object)
            .AddSingleton(tonies.Object)
            .AddSingleton(Mock.Of<IFileStorageService>()).BuildServiceProvider();
        using var worker = new TonieUploadJobProcessor(services,
            NullLogger<TonieUploadJobProcessor>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                await using var db = await factory.CreateDbContextAsync(timeout.Token);
                var statuses = await db.TonieUploadJobs.OrderBy(j => j.Id)
                    .Select(j => j.Status).ToListAsync(timeout.Token);
                if (statuses.SequenceEqual(new[] { "Completed", "Failed" })) break;
                await Task.Delay(10, timeout.Token);
            }
            tonies.VerifyNoOtherCalls();
            jobs.VerifyNoOtherCalls();
        }
        finally
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await worker.StopAsync(stop.Token);
        }
    }

    [Fact]
    public async Task Restart_DrainsMoreJobsThanChannelCapacity()
    {
        var factory = Factory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.TonieUploadJobs.AddRange(Enumerable.Range(1, 51).Select(id =>
                new TonieUploadJob { Id = id, UserId = "owner", HouseholdId = "home",
                    TonieId = "tonie", StatusEnum = TonieUploadJobStatus.Pending }));
            await db.SaveChangesAsync();
        }
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var jobs = new Mock<ITonieUploadJobService>();
        jobs.Setup(j => j.GetJobByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                if (Interlocked.Increment(ref count) == 51) drained.TrySetResult();
                return (TonieUploadJob?)null;
            });
        using var services = new ServiceCollection()
            .AddSingleton(factory).AddSingleton(jobs.Object)
            .AddSingleton(Mock.Of<ITonieService>())
            .AddSingleton(Mock.Of<IFileStorageService>()).BuildServiceProvider();
        using var worker = new TonieUploadJobProcessor(services,
            NullLogger<TonieUploadJobProcessor>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await worker.StopAsync(stop.Token);
        }
    }

    [Fact]
    public async Task DeletingOneLibraryEntry_PreservesAnotherUsersSharedFile()
    {
        var factory = Factory();
        var fileId = Guid.NewGuid();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.FileUploads.Add(new FileUpload { Id = fileId, FileName = "shared.mp3",
                ContentType = "audio/mpeg", Provider = StorageProvider.S3Railway,
                StoragePath = "podcasts/shared.mp3" });
            db.MediaLibraryItems.AddRange(
                new MediaLibraryItem { Id = 1, UserId = "alice", Title = "Episode", FileUploadId = fileId },
                new MediaLibraryItem { Id = 2, UserId = "bob", Title = "Episode", FileUploadId = fileId });
            await db.SaveChangesAsync();
        }
        var storage = new Mock<IFileStorageService>();
        var service = new MediaLibraryService(factory, storage.Object,
            Mock.Of<IStoragePreferenceService>(), NullLogger<MediaLibraryService>.Instance);
        Assert.True(await service.DeleteLibraryItemAsync(1, "alice"));
        storage.Verify(s => s.DeleteFileAsync(It.IsAny<string>(), It.IsAny<int?>(),
            It.IsAny<CancellationToken>()), Times.Never);
        await using var result = await factory.CreateDbContextAsync();
        Assert.NotNull(await result.FileUploads.FindAsync(fileId));
        Assert.True(await result.MediaLibraryItems.AnyAsync(i => i.Id == 2 && i.UserId == "bob"));
    }
}
