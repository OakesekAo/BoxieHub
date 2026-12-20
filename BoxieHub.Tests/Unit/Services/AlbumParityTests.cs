using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services;
using BoxieHub.Services.Albums;
using BoxieHub.Services.Family;
using BoxieHub.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using static BoxieHub.Tests.Fixtures.ParityFixture;

namespace BoxieHub.Tests.Unit.Services;

public class AlbumParityTests : IAsyncLifetime
{
    private readonly ParityFixture f = new();
    public Task InitializeAsync() => f.SeedAsync();
    public async Task DisposeAsync() => await f.DisposeAsync();

    [Fact]
    public async Task DeviceUploadWithoutBrowserMetadataRemainsUsableInAlbumPreview()
    {
        var preferences = new Mock<IStoragePreferenceService>();
        preferences.Setup(p => p.GetDefaultProviderAsync(Owner, It.IsAny<CancellationToken>()))
            .ReturnsAsync(StorageProvider.Database);
        var library = new MediaLibraryService(f.Factory, f.Storage.Object, preferences.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MediaLibraryService>.Instance);
        var analysis = new BoxieHub.Services.Audio.AudioAnalysisService(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BoxieHub.Services.Audio.AudioAnalysisService>.Instance);
        var uploads = new AudioFileImportService(library, analysis);
        using var audio = new MemoryStream();
        using (var writer = new BinaryWriter(audio, System.Text.Encoding.ASCII, true))
        {
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write(32036);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000);
            writer.Write((short)2); writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data")); writer.Write(32000);
            writer.Write(new byte[32000]);
        }
        audio.Position = 0;
        var item = await uploads.SaveAsync(Owner, audio, new MediaLibraryItemDto
        {
            Title = "Phone recording", OriginalFileName = "phone.wav",
            DurationSeconds = 0, ContentType = "", FileSizeBytes = 0
        });
        Assert.Equal(1f, item.DurationSeconds);
        Assert.Equal(32044, item.FileSizeBytes);
        var album = await f.AlbumAsync(item.Id);
        var preview = await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append);
        Assert.Equal(f.Current.SecondsPresent + 1, preview.TotalSeconds);
    }

    [Fact]
    public async Task AlbumsRetainOrderAndRejectOtherUsersTracks()
    {
        var album = await f.AlbumAsync(3, 1, 2);
        Assert.Equal(new[] { 3, 1, 2 }, (await f.Albums.GetAlbumAsync(Owner, album.Id)).Tracks.OrderBy(t => t.Position).Select(t => t.MediaLibraryItemId));
        await f.Albums.SaveAlbumAsync(Owner, album.Id, "Reordered", null, null, false, 0, [2, 3, 1], album.Revision);
        Assert.Equal(new[] { 2, 3, 1 }, (await f.Albums.GetAlbumAsync(Owner, album.Id)).Tracks.OrderBy(t => t.Position).Select(t => t.MediaLibraryItemId));
        await Assert.ThrowsAsync<WorkflowException>(() => f.AlbumAsync(4));
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.GetAlbumAsync("other", album.Id));
        Assert.Empty(await f.Albums.GetAlbumsAsync("other"));
    }

    [Fact]
    public async Task NestedAlbumsInheritCoversAndHiddenParentsHideDescendants()
    {
        var parent = await f.AlbumAsync();
        await f.Albums.SetCoverAsync(Owner, parent.Id, [137, 80, 78, 71, 13, 10, 26, 10]);
        parent = await f.Albums.GetAlbumAsync(Owner, parent.Id);
        var child = await f.Albums.SaveAlbumAsync(Owner, null, "Child", null, parent.Id, false, 0, [1]);
        Assert.Equal(await f.Albums.GetCoverUrlAsync(Owner, parent.Id), await f.Albums.GetCoverUrlAsync(Owner, child.Id));
        await f.Albums.SaveAlbumAsync(Owner, parent.Id, parent.Title, null, null, true, 0, [], parent.Revision);
        Assert.Empty(await f.Albums.GetAlbumsAsync(Owner, true));
        Assert.Equal(2, (await f.Albums.GetAlbumsAsync(Owner)).Count);
    }

    [Fact]
    public async Task AlbumCyclesStaleEditsAndForeignParentAreRejected()
    {
        var root = await f.AlbumAsync();
        var child = await f.Albums.SaveAlbumAsync(Owner, null, "Child", null, root.Id, false, 0, []);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.SaveAlbumAsync(Owner, root.Id, root.Title, null, child.Id, false, 0, [], root.Revision));
        await f.Albums.SaveAlbumAsync(Owner, root.Id, "Updated", null, null, false, 0, [], root.Revision);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.SaveAlbumAsync(Owner, root.Id, "Old tab", null, null, false, 0, [], root.Revision));
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.SaveAlbumAsync("other", null, "Invalid", null, root.Id, false, 0, []));
    }

    [Fact]
    public async Task PreviewChecksCapacityUnknownDurationsAndOwnership()
    {
        var album = await f.AlbumAsync(1);
        f.Current.SecondsRemaining = 60;
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append));
        var preview = await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Replace);
        Assert.Equal(120, preview.TotalSeconds);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.PreviewAsync("other", album.Id, "home", "tonie", AlbumUploadMode.Replace));
        await using var db = await f.Factory.CreateDbContextAsync();
        (await db.MediaLibraryItems.FindAsync(1))!.DurationSeconds = 0;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Replace));
    }

    [Fact]
    public async Task ChangedCloudChaptersRequireAnotherConfirmation()
    {
        var album = await f.AlbumAsync(1);
        var preview = await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append);
        f.Current.Chapters![0].Title = "Changed on another device";
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.ConfirmAsync(Owner, preview, Guid.NewGuid()));
        Assert.Empty(await f.Uploads.GetJobsAsync(Owner));
    }

    [Fact]
    public async Task DoubleConfirmationQueuesOnlyOneJobAndJobsArePrivate()
    {
        var album = await f.AlbumAsync(1, 2);
        var preview = await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append);
        var request = Guid.NewGuid();
        var a = await f.Uploads.ConfirmAsync(Owner, preview, request);
        var b = await f.Uploads.ConfirmAsync(Owner, preview, request);
        Assert.Equal(a.Id, b.Id);
        Assert.Null(await f.Uploads.GetJobAsync("other", a.Id));
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.CancelAsync("other", a.Id));
    }

    [Theory]
    [InlineData(AlbumUploadMode.Append, 3)]
    [InlineData(AlbumUploadMode.Replace, 2)]
    public async Task AlbumStagesAllTracksThenPatchesOnceInOrder(AlbumUploadMode mode, int count)
    {
        var job = await f.QueueAsync(mode);
        await f.ProcessAsync(job.Id);
        var completed = (await f.Uploads.GetJobAsync(Owner, job.Id))!;
        Assert.Equal(AlbumUploadStatus.Completed, completed.Status);
        Assert.Equal(count, f.Current.Chapters!.Count);
        Assert.Equal(new[] { "Track 2", "Track 1" }, f.Current.Chapters.TakeLast(2).Select(c => c.Title));
        f.Cloud.Verify(c => c.StageAudioAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        VerifyPatch(Times.Once());
        await f.ProcessAsync(job.Id);
        VerifyPatch(Times.Once());
        var current = await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]);
        Assert.Single(current["home/tonie"]);
        f.Current.Chapters.RemoveAt(f.Current.Chapters.Count - 1);
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"]);
    }

    [Fact]
    public async Task LaterAppendRetainsEarlierAlbumAndUsageWhenCloudReassignsEveryId()
    {
        f.ReassignEveryChapter = true;
        var first = await f.QueueAsync();
        await f.ProcessAsync(first.Id);
        var second = await f.QueueAsync();
        await f.ProcessAsync(second.Id);
        Assert.Equal(2, (await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"].Count);
        await using var db = await f.Factory.CreateDbContextAsync();
        var ids = f.Current.Chapters!.Select(c => c.Id).ToHashSet();
        Assert.All(await db.MediaLibraryUsages.ToListAsync(), u => Assert.Contains(u.ChapterId, ids));
    }

    [Fact]
    public async Task CloudTranscodingMustFinishBeforeCompletion()
    {
        f.TranscodeAfterPatch = true;
        var job = await f.QueueAsync();
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Transcoding, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"]);
        f.Current.Transcoding = false;
        f.Current.Chapters!.ForEach(c => c.Transcoding = false);
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Completed, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Once());
    }

    [Fact]
    public async Task FailedStagingNeverChangesTonie()
    {
        f.Cloud.SetupSequence(c => c.StageAudioAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("first").ThrowsAsync(new IOException("private storage response"));
        var job = await f.QueueAsync();
        await f.ProcessAsync(job.Id);
        var failed = (await f.Uploads.GetJobAsync(Owner, job.Id))!;
        Assert.Equal(AlbumUploadStatus.Failed, failed.Status);
        Assert.DoesNotContain("private storage response", failed.Message);
        VerifyPatch(Times.Never());
    }

    [Fact]
    public async Task PendingCancellationNeverStagesOrChangesTonie()
    {
        var job = await f.QueueAsync();
        await f.Uploads.CancelAsync(Owner, job.Id);
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Cancelled, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        f.Cloud.Verify(c => c.StageAudioAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Never());
        VerifyPatch(Times.Never());
    }

    [Fact]
    public async Task RestartDuringApplyingDoesNotRepeatCloudMutation()
    {
        var job = await f.QueueAsync();
        await using (var db = await f.Factory.CreateDbContextAsync())
        {
            var stored = (await db.AlbumUploads.FindAsync(job.Id))!;
            stored.Status = AlbumUploadStatus.Applying;
            await db.SaveChangesAsync();
        }
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.NeedsReview, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Never());
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.CancelAsync(Owner, job.Id));
    }

    [Fact]
    public async Task ChangedTonieAfterQueueStopsBeforePatch()
    {
        var job = await f.QueueAsync();
        f.Current.Chapters![0].Title = "New external edit";
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Failed, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Never());
    }

    [Fact]
    public async Task RemovedHouseholdMembershipStopsQueuedUpload()
    {
        var job = await f.QueueAsync();
        await using (var db = await f.Factory.CreateDbContextAsync())
        {
            db.HouseholdMembers.RemoveRange(db.HouseholdMembers);
            await db.SaveChangesAsync();
        }
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Failed, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Never());
    }

    [Theory]
    [InlineData("../escape/song.mp3")]
    [InlineData("album/../song.mp3")]
    [InlineData("C:/album/song.mp3")]
    [InlineData("/album/song.mp3")]
    public void FolderImportsRejectUnsafeLogicalPaths(string path) =>
        Assert.Throws<WorkflowException>(() => FolderAlbumImportService.ValidatePath(path));

    [Fact]
    public async Task CoverReplacementAndAlbumDeletionPreserveLibraryAndEnforceHistory()
    {
        var album = await f.AlbumAsync(1);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.SetCoverAsync(Owner, album.Id, [1, 2, 3]));
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.SetCoverAsync("other", album.Id, [255, 216, 255]));
        await f.Albums.SetCoverAsync(Owner, album.Id, [255, 216, 255]);
        var oldCover = (await f.Albums.GetAlbumAsync(Owner, album.Id)).CoverId!.Value;
        await f.Albums.SetCoverAsync(Owner, album.Id, System.Text.Encoding.ASCII.GetBytes("GIF89a"));
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.Null(await db.FileUploads.FindAsync(oldCover));
        await f.Albums.SetCoverAsync(Owner, album.Id, null);
        Assert.Null(await f.Albums.GetCoverUrlAsync(Owner, album.Id));
        await f.Albums.SetCoverAsync(Owner, album.Id, System.Text.Encoding.ASCII.GetBytes("RIFF1234WEBP"));
        var child = await f.Albums.SaveAlbumAsync(Owner, null, "Child", null, album.Id, false, 0, []);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.DeleteAlbumAsync(Owner, album.Id));
        await f.Albums.DeleteAlbumAsync(Owner, child.Id);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.DeleteAlbumAsync("other", album.Id));
        await f.Albums.DeleteAlbumAsync(Owner, album.Id);
        Assert.NotNull(await db.MediaLibraryItems.FindAsync(1));
        Assert.Empty(await f.Albums.GetAlbumsAsync(Owner));
        var queued = await f.QueueAsync();
        await Assert.ThrowsAsync<WorkflowException>(() => f.Albums.DeleteAlbumAsync(Owner, queued.AlbumId));
    }

    [Fact]
    public async Task CurrentAlbumRequiresCompletedUneditedAlbumAndEveryConfirmedChapter()
    {
        var job = await f.QueueAsync();
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"]);
        await f.ProcessAsync(job.Id);
        Assert.Single((await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"]);
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync("other", [f.Current]))["home/tonie"]);
        var chapters = f.Current.Chapters!.ToList();
        f.Current.Chapters.RemoveAt(f.Current.Chapters.Count - 1);
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"]);
        f.Current.Chapters = chapters;
        var album = await f.Albums.GetAlbumAsync(Owner, job.AlbumId);
        await f.Albums.SaveAlbumAsync(Owner, album.Id, "Changed album", null, null, false, 0, [3], album.Revision);
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"]);
    }

    [Fact]
    public async Task ListenerAssignmentRemovedDuringStagingPreventsCloudMutation()
    {
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", FamilyService.Avatars[0], [1]);
        var job = await f.QueueAsync(profileId: profile.Id);
        f.Cloud.Setup(c => c.StageAudioAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await f.Family.SaveProfileAsync(Owner, profile.Id, profile.Name, profile.Avatar, []);
                return "staged";
            });
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Failed, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Never());
    }

    [Fact]
    public async Task PartialCloudPatchResponseRequiresInspectionAndIsNeverReplayed()
    {
        var job = await f.QueueAsync();
        f.Cloud.Setup(c => c.PatchCreativeTonieAsync(It.IsAny<string>(), It.IsAny<string>(), "home", "tonie",
            It.IsAny<string>(), It.IsAny<List<BoxieHub.Models.BoxieCloud.ChapterDto>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(f.Current);
        await f.ProcessAsync(job.Id);
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.NeedsReview, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Once());
        Assert.Empty((await f.Uploads.GetCurrentAlbumsAsync(Owner, [f.Current]))["home/tonie"]);
    }

    [Fact]
    public async Task CancellingDuringStagingNeverPatchesChapters()
    {
        var job = await f.QueueAsync();
        f.Cloud.Setup(c => c.StageAudioAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(async () => { await f.Uploads.CancelAsync(Owner, job.Id); return "staged"; });
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Cancelled, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Never());
    }

    [Fact]
    public async Task AlbumChangedDuringStagingStopsBeforePatch()
    {
        var job = await f.QueueAsync();
        f.Cloud.Setup(c => c.StageAudioAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                var album = await f.Albums.GetAlbumAsync(Owner, job.AlbumId);
                await f.Albums.SaveAlbumAsync(Owner, album.Id, "Changed", null, null, false, 0,
                    album.Tracks.OrderBy(t => t.Position).Select(t => t.MediaLibraryItemId).ToList(), album.Revision);
                return "staged";
            });
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Failed, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Never());
    }

    [Fact]
    public async Task RestartDuringStagingReusesAlreadyStagedFiles()
    {
        var job = await f.QueueAsync();
        await using (var db = await f.Factory.CreateDbContextAsync())
        {
            var stored = (await db.AlbumUploads.FindAsync(job.Id))!;
            stored.Status = AlbumUploadStatus.Staging;
            stored.TracksJson = System.Text.Json.JsonSerializer.Serialize(stored.Tracks.Select(t => t with { CloudFileId = "already-staged" }));
            await db.SaveChangesAsync();
        }
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.Completed, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        f.Cloud.Verify(c => c.StageAudioAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Never());
        VerifyPatch(Times.Once());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TranscodingErrorsAndTimeoutsRequireReviewWithoutRepeatingPatch(bool timeout)
    {
        f.TranscodeAfterPatch = true;
        var job = await f.QueueAsync();
        await f.ProcessAsync(job.Id);
        if (timeout)
        {
            await using var db = await f.Factory.CreateDbContextAsync();
            var stored = (await db.AlbumUploads.FindAsync(job.Id))!;
            stored.Created = DateTimeOffset.UtcNow.AddHours(-1);
            await db.SaveChangesAsync();
        }
        else f.Current.TranscodingErrors = [new() { Reason = "Invalid audio" }];
        await f.ProcessAsync(job.Id);
        Assert.Equal(AlbumUploadStatus.NeedsReview, (await f.Uploads.GetJobAsync(Owner, job.Id))!.Status);
        VerifyPatch(Times.Once());
    }

    private void VerifyPatch(Times times) => f.Cloud.Verify(c => c.PatchCreativeTonieAsync(It.IsAny<string>(), It.IsAny<string>(),
        It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<List<BoxieHub.Models.BoxieCloud.ChapterDto>>(), It.IsAny<CancellationToken>()), times);
}
