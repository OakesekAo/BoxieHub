using BoxieHub.Models;
using BoxieHub.Models.BoxieCloud;
using BoxieHub.Services;
using BoxieHub.Services.Albums;
using BoxieHub.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using static BoxieHub.Tests.Fixtures.ParityFixture;

namespace BoxieHub.Tests.Unit.Services;

public class ChapterIdentityReconciliationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedReorderRemapsCompletedAndTranscodingJobsWithoutChangingConfirmation(bool transcoding)
    {
        await using var f = new ParityFixture();
        await f.SeedAsync();
        var job = await f.QueueAsync();
        await f.ProcessAsync(job.Id);
        await using var db = await f.Factory.CreateDbContextAsync();
        var stored = await db.AlbumUploads.SingleAsync();
        stored.Status = transcoding ? AlbumUploadStatus.Transcoding : AlbumUploadStatus.Completed;
        await db.SaveChangesAsync();
        var snapshot = stored.BeforeChaptersJson;
        var requested = f.Current.Chapters!.AsEnumerable().Reverse().ToList();
        var response = Response(requested);
        await ChapterIdentityReconciliation.ApplyAsync(db, "home", "tonie", requested, response);
        await db.SaveChangesAsync();
        Assert.All(stored.Tracks, t => Assert.Contains(t.ChapterId, response.Chapters!.Select(c => c.Id)));
        Assert.Equal(snapshot, stored.BeforeChaptersJson);
        Assert.All(await db.MediaLibraryUsages.ToListAsync(), u => Assert.Contains(u.ChapterId, response.Chapters!.Select(c => c.Id)));
        f.Current = response;
        if (transcoding)
        {
            await f.ProcessAsync(job.Id);
            Assert.Equal(AlbumUploadStatus.Completed, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        }
        f.Cloud.Verify(c => c.PatchCreativeTonieAsync(Moq.It.IsAny<string>(), Moq.It.IsAny<string>(),
            "home", "tonie", Moq.It.IsAny<string>(), Moq.It.IsAny<List<ChapterDto>>(),
            Moq.It.IsAny<CancellationToken>()), Moq.Times.Once);
    }

    [Fact]
    public async Task TranscodingPollWaitsForMutationThenReloadsReconciledIdentities()
    {
        await using var f = new ParityFixture();
        await f.SeedAsync();
        f.TranscodeAfterPatch = true;
        var job = await f.QueueAsync();
        await f.ProcessAsync(job.Id);
        var gate = await TonieMutationGate.EnterAsync("home", "tonie", CancellationToken.None);
        var poll = f.ProcessAsync(job.Id);
        try
        {
            Assert.False(poll.IsCompleted);
            var requested = f.Current.Chapters!;
            var response = Response(requested);
            await using var db = await f.Factory.CreateDbContextAsync();
            await ChapterIdentityReconciliation.ApplyAsync(db, "home", "tonie", requested, response);
            await db.SaveChangesAsync();
            f.Current = response;
        }
        finally { gate.Dispose(); }
        await poll;
        Assert.Equal(AlbumUploadStatus.Completed, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
    }

    [Fact]
    public async Task IndividualUploadAndChapterEditsUseConfirmedCloudIdentities()
    {
        await using var f = new ParityFixture();
        await f.SeedAsync();
        f.ReassignEveryChapter = true;
        var job = await f.QueueAsync();
        await f.ProcessAsync(job.Id);
        await using (var seed = await f.Factory.CreateDbContextAsync())
        {
            seed.TonieCredentials.Add(new TonieCredential { UserId = Owner, IsDefault = true,
                TonieUsername = "test", EncryptedPassword = "protected", DisplayName = "Test" });
            await seed.SaveChangesAsync();
        }
        var encryption = new Mock<ICredentialEncryptionService>();
        encryption.Setup(e => e.Unprotect("protected")).Returns("test");
        f.Cloud.Setup(c => c.GetCreativeTonieDetailsAsync(It.IsAny<string>(), It.IsAny<string>(), "home", "tonie",
            It.IsAny<CancellationToken>())).ReturnsAsync(() => f.Current);
        f.Cloud.Setup(c => c.SyncAudioAsync(It.IsAny<string>(), It.IsAny<string>(), "home", "tonie",
            It.IsAny<Stream>(), "Extra", It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            var requested = f.Current.Chapters!.Concat([new ChapterDto { Id = "extra", Title = "Extra", Seconds = 3 }]).ToList();
            f.Current = Response(requested);
            return new SyncResultDto { Success = true, RequestedChapters = requested, UpdatedTonie = f.Current };
        });
        var preferences = new Mock<IStoragePreferenceService>();
        var service = new TonieService(f.Cloud.Object, encryption.Object, f.Factory, f.Storage.Object,
            preferences.Object, NullLogger<TonieService>.Instance);
        using var audio = new MemoryStream([1]);
        Assert.True((await service.UploadAudioToTonieAsync(Owner, "home", "tonie", audio, "Extra")).Success);
        await AssertTrackedAsync();
        await service.ReorderChaptersAsync(Owner, "home", "tonie", "Bear", f.Current.Chapters!.AsEnumerable().Reverse().ToList());
        await AssertTrackedAsync();
        Assert.True(await service.UpdateChapterTitleAsync(Owner, "home", "tonie", f.Current.Chapters![1].Id, "Renamed"));
        await AssertTrackedAsync();
        // Delete a library track, retaining all other response identities.
        var deleted = (await f.Uploads.GetJobAsync(Owner, job.Id))!.Tracks[0].ChapterId;
        Assert.True(await service.DeleteChapterAsync(Owner, "home", "tonie", deleted));
        await AssertTrackedAsync();
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"]);

        async Task AssertTrackedAsync()
        {
            await using var db = await f.Factory.CreateDbContextAsync();
            Assert.All(await db.MediaLibraryUsages.ToListAsync(),
                u => Assert.Contains(u.ChapterId, f.Current.Chapters!.Select(c => c.Id)));
        }
    }

    [Fact]
    public async Task RenameRetainsIdentityAndUpdatesUsageTitleWhileDeletedTrackStopsAlbumMatching()
    {
        await using var f = new ParityFixture();
        await f.SeedAsync();
        var job = await f.QueueAsync();
        await f.ProcessAsync(job.Id);
        var requested = f.Current.Chapters!.Skip(1).Take(1).ToList();
        requested[0].Title = "Parent's new title";
        var response = Response(requested);
        await using var db = await f.Factory.CreateDbContextAsync();
        await ChapterIdentityReconciliation.ApplyAsync(db, "home", "tonie", requested, response);
        await db.SaveChangesAsync();
        var retained = await db.MediaLibraryUsages.SingleAsync(u => u.ChapterId == response.Chapters![0].Id);
        Assert.Equal("Parent's new title", retained.ChapterTitle);
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync(Owner, [response]))["home/tonie"]);
    }

    [Theory]
    [InlineData("wrong-count")]
    [InlineData("wrong-order")]
    [InlineData("duplicate-id")]
    [InlineData("wrong-tonie")]
    [InlineData("duplicate-titles-wrong-duration")]
    public async Task UnexpectedResponseNeverRewritesKnownIdentities(string fault)
    {
        await using var f = new ParityFixture();
        await f.SeedAsync();
        var job = await f.QueueAsync();
        await f.ProcessAsync(job.Id);
        var requested = f.Current.Chapters!;
        if (fault == "duplicate-titles-wrong-duration")
            requested.ForEach(c => c.Title = "Same title");
        var response = Response(requested);
        if (fault == "wrong-count") response.Chapters!.RemoveAt(0);
        if (fault == "wrong-order") response.Chapters!.Reverse();
        if (fault == "duplicate-id") response.Chapters![1].Id = response.Chapters[0].Id;
        if (fault == "wrong-tonie") response.Id = "another";
        if (fault == "duplicate-titles-wrong-duration") response.Chapters!.Reverse();
        await using var db = await f.Factory.CreateDbContextAsync();
        await Assert.ThrowsAsync<WorkflowException>(() =>
            ChapterIdentityReconciliation.ApplyAsync(db, "home", "tonie", requested, response));
        Assert.False(db.ChangeTracker.HasChanges());
    }

    private static CreativeTonieDto Response(IReadOnlyList<ChapterDto> requested) => new()
    {
        Id = "tonie", HouseholdId = "home", Name = "Bear", ImageUrl = "",
        Chapters = requested.Select((c, i) => new ChapterDto
        { Id = $"changed-{i}", Title = c.Title, Seconds = c.Seconds, File = $"changed-file-{i}" }).ToList()
    };
}
