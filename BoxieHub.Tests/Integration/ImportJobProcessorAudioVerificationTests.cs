using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services;
using BoxieHub.Services.Audio;
using BoxieHub.Services.Import;
using BoxieHub.Services.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace BoxieHub.Tests.Integration;

// These run the actual hosted worker and real library/database storage. Only the
// external download and duration analyser are substituted at their I/O boundaries.
public class ImportJobProcessorAudioVerificationTests
{
    [Fact]
    public async Task CancellationDuringLibrarySaveWaitsAndCannotOverwriteCompletedJob()
    {
        await using var fixture = new Fixture { HoldSaving = true };
        var job = await fixture.SeedAsync(ImportSource.YouTube, 30);
        using var worker = fixture.CreateWorker();
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await fixture.SavingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var cancellation = fixture.CancelAsync(job.Id);
            Assert.False(cancellation.IsCompleted);
            fixture.ContinueSaving.TrySetResult();
            Assert.False(await cancellation.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { fixture.ContinueSaving.TrySetResult(); await worker.StopAsync(CancellationToken.None); }
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.Equal(ImportJobStatus.Completed, (await db.ImportJobs.FindAsync(job.Id))!.StatusEnum);
        Assert.Single(await db.MediaLibraryItems.ToListAsync());
        Assert.Single(await db.FileUploads.ToListAsync());
    }

    [Fact]
    public async Task CancellingBlockedDownloadStopsNetworkAndPreservesCancelledStatus()
    {
        await using var fixture = new Fixture();
        var job = await fixture.SeedAsync(ImportSource.YouTube, 30);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MemoryStream? partial = null;
        fixture.YouTube.Setup(s => s.DownloadAudioAsync(It.IsAny<string>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, IProgress<double>? _, CancellationToken ct) =>
            {
                using var bytes = partial = new MemoryStream([1, 2]);
                started.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, ct); return (Stream)bytes; }
                finally { cancelled.TrySetResult(); }
            });
        using var worker = fixture.CreateWorker();
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(await fixture.CancelAsync(job.Id));
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { await worker.StopAsync(CancellationToken.None); }
        Assert.False(partial!.CanRead);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.Equal(ImportJobStatus.Cancelled, (await db.ImportJobs.FindAsync(job.Id))!.StatusEnum);
        Assert.Empty(await db.MediaLibraryItems.ToListAsync());
        Assert.Empty(await db.FileUploads.ToListAsync());
    }

    [Theory]
    [InlineData(ImportSource.YouTube)]
    [InlineData(ImportSource.Podcast)]
    public async Task WorkerDownloadsVerifiesAndPersistsAudio(ImportSource source)
    {
        await using var fixture = new Fixture();
        var job = await fixture.SeedAsync(source, 1019000);
        fixture.Analysis.Setup(a => a.GetActualDurationAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(1019f);
        var result = await fixture.RunAsync(job.Id);
        Assert.Equal(ImportJobStatus.Completed, result.StatusEnum);
        Assert.Equal(100, result.ProgressPercentage);
        Assert.Equal(1019f, result.SourceDurationSeconds);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var saved = await db.MediaLibraryItems.Include(m => m.FileUpload).SingleAsync();
        Assert.Equal(result.MediaLibraryItemId, saved.Id);
        Assert.Equal(1019f, saved.DurationSeconds);
        Assert.Equal(fixture.Bytes, saved.FileUpload!.Data);
        Assert.Equal(StorageProvider.Database, saved.FileUpload.Provider);
    }

    [Fact]
    public async Task WorkerRejectsVerifiedOversizeDurationAndDisposesDownload()
    {
        await using var fixture = new Fixture();
        var job = await fixture.SeedAsync(ImportSource.YouTube, 30);
        fixture.Analysis.Setup(a => a.GetActualDurationAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(7200f);
        var result = await fixture.RunAsync(job.Id);
        Assert.Equal(ImportJobStatus.Failed, result.StatusEnum);
        Assert.Contains("90 minutes", result.ErrorMessage);
        Assert.False(fixture.LastDownload!.CanRead);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.Empty(await db.MediaLibraryItems.ToListAsync());
    }

    [Fact]
    public async Task WorkerRecordsDownloadFailureWithoutSavingEmptyFile()
    {
        await using var fixture = new Fixture();
        var job = await fixture.SeedAsync(ImportSource.YouTube, 30);
        fixture.YouTube.Setup(s => s.DownloadAudioAsync(It.IsAny<string>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("HTTP 403"));
        var result = await fixture.RunAsync(job.Id);
        Assert.Equal(ImportJobStatus.Failed, result.StatusEnum);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.Empty(await db.FileUploads.ToListAsync());
    }

    [Fact]
    public async Task PodcastAlreadyDownloadedReusesFileWithoutDownloadingAgain()
    {
        await using var fixture = new Fixture();
        var first = await fixture.SeedAsync(ImportSource.Podcast, 30);
        await using (var db = await fixture.Factory.CreateDbContextAsync())
        {
            db.PodcastEpisodeCache.Add(new PodcastEpisodeCache { AudioUrl = first.SourceUrl, EpisodeGuid = "episode", Title = "Episode", CachedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        var result = await fixture.RunAsync(first.Id);
        Assert.Equal(ImportJobStatus.Completed, result.StatusEnum);
        var second = await fixture.SeedAsync(ImportSource.Podcast, 30);
        result = await fixture.RunAsync(second.Id);
        Assert.Equal(ImportJobStatus.Completed, result.StatusEnum);
        fixture.Podcast.Verify(s => s.DownloadEpisodeAsync(It.IsAny<string>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()), Times.Once);
        await using var verify = await fixture.Factory.CreateDbContextAsync();
        Assert.Single(await verify.FileUploads.ToListAsync());
        Assert.Single(await verify.MediaLibraryItems.ToListAsync());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public readonly byte[] Bytes = [1, 2, 3, 4];
        public readonly Mock<IYouTubeImportService> YouTube = new();
        public readonly Mock<IPodcastImportService> Podcast = new();
        public readonly Mock<IAudioAnalysisService> Analysis = new();
        public MemoryStream? LastDownload;
        public bool HoldSaving;
        public TaskCompletionSource SavingStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueSaving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ServiceProvider services;
        public IDbContextFactory<ApplicationDbContext> Factory => services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        public Fixture()
        {
            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            registrations.AddDbContextFactory<ApplicationDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
            registrations.AddSingleton(YouTube.Object); registrations.AddSingleton(Podcast.Object); registrations.AddSingleton(Analysis.Object);
            registrations.AddSingleton<ImportJobCancellation>();
            registrations.AddScoped<IImportJobService, ImportJobService>();
            registrations.AddScoped<IStoragePreferenceService, StoragePreferenceService>();
            registrations.AddScoped<IFileStorageService, DatabaseFileStorageService>();
            registrations.AddScoped<MediaLibraryService>();
            registrations.AddScoped<IMediaLibraryService>(sp =>
            {
                var actual = sp.GetRequiredService<MediaLibraryService>();
                if (!HoldSaving) return actual;
                var barrier = new Mock<IMediaLibraryService>(MockBehavior.Strict);
                barrier.Setup(s => s.AddToLibraryAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<MediaLibraryItemDto>(),
                        It.IsAny<StorageProvider?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
                    .Returns(async (string user, Stream stream, MediaLibraryItemDto dto, StorageProvider? provider, int? account, CancellationToken ct) =>
                    {
                        SavingStarted.TrySetResult();
                        await ContinueSaving.Task.WaitAsync(ct);
                        return await actual.AddToLibraryAsync(user, stream, dto, provider, account, ct);
                    });
                return barrier.Object;
            });
            services = registrations.BuildServiceProvider();
            YouTube.Setup(s => s.DownloadAudioAsync(It.IsAny<string>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromResult<Stream>(LastDownload = new MemoryStream(Bytes)));
            Podcast.Setup(s => s.DownloadEpisodeAsync(It.IsAny<string>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromResult<Stream>(LastDownload = new MemoryStream(Bytes)));
            Analysis.Setup(s => s.GetActualDurationAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(30f);
        }
        public async Task<ImportJob> SeedAsync(ImportSource source, float duration)
        {
            await using var db = await Factory.CreateDbContextAsync();
            var job = new ImportJob { UserId = "test-user", Source = source, SourceTitle = "Story", SourceUrl = "https://example.com/episode.mp3", SourceDurationSeconds = duration };
            db.ImportJobs.Add(job); await db.SaveChangesAsync(); return job;
        }
        public async Task<ImportJob> RunAsync(int id)
        {
            using var worker = CreateWorker();
            await worker.StartAsync(CancellationToken.None);
            try
            {
                // Startup recovery discovers the seeded Pending job.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (true)
                {
                    await using var db = await Factory.CreateDbContextAsync(timeout.Token);
                    var result = await db.ImportJobs.AsNoTracking().SingleAsync(j => j.Id == id, timeout.Token);
                    if (result.StatusEnum is ImportJobStatus.Completed or ImportJobStatus.Failed or ImportJobStatus.Cancelled) return result;
                    await Task.Delay(20, timeout.Token);
                }
            }
            finally { await worker.StopAsync(CancellationToken.None); }
        }
        public ValueTask DisposeAsync() => services.DisposeAsync();
        public ImportJobProcessor CreateWorker() => new(services, services.GetRequiredService<ILogger<ImportJobProcessor>>(), services.GetRequiredService<ImportJobCancellation>());
        public async Task<bool> CancelAsync(int id)
        {
            using var scope = services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IImportJobService>().CancelJobAsync(id, "test-user");
        }
    }
}
