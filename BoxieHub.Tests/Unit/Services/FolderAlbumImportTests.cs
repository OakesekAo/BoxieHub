using BoxieHub.Models;
using BoxieHub.Services;
using BoxieHub.Services.Albums;
using BoxieHub.Services.Audio;
using BoxieHub.Services.Storage;
using BoxieHub.Tests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using static BoxieHub.Tests.Fixtures.ParityFixture;

namespace BoxieHub.Tests.Unit.Services;

public class FolderAlbumImportTests
{
    [Fact]
    public async Task FolderImportKeepsNestingCoversHiddenMarkersAndFilenameOrder()
    {
        await using var f = new ParityFixture();
        await f.SeedAsync();
        var preferences = new Mock<IStoragePreferenceService>();
        preferences.Setup(p => p.GetDefaultProviderAsync(Owner, It.IsAny<CancellationToken>())).ReturnsAsync(StorageProvider.Database);
        var library = new MediaLibraryService(f.Factory, f.Storage.Object, preferences.Object, NullLogger<MediaLibraryService>.Instance);
        var audio = new Mock<IAudioAnalysisService>();
        audio.Setup(a => a.GetActualDurationAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(60f);
        var importer = new FolderAlbumImportService(f.Albums, library, audio.Object);
        var files = new List<FolderImportFile>
        {
            File("Stories/cover.png", [137, 80, 78, 71, 13, 10, 26, 10]),
            File("Stories/Adventure/02 End.mp3", [1, 2]),
            File("Stories/Adventure/01 Start.mp3", [1, 2]),
            File("Stories/Secret/.hidden", []),
            File("Stories/Secret/Private.mp3", [1, 2]),
            File("Stories/.@__thumb/ignored.mp3", [1, 2])
        };
        var result = await importer.ImportAsync(Owner, files);
        Assert.Equal(3, result.Albums);
        Assert.Equal(3, result.Tracks);
        Assert.Empty(result.Warnings);
        var albums = await f.Albums.GetAlbumsAsync(Owner);
        var adventure = albums.Single(a => a.Title == "Adventure");
        Assert.Equal(result.RootAlbumId, adventure.ParentId);
        Assert.Equal(new[] { "01 Start", "02 End" }, adventure.Tracks.OrderBy(t => t.Position).Select(t => t.MediaLibraryItem.Title));
        Assert.Equal(await f.Albums.GetCoverUrlAsync(Owner, result.RootAlbumId), await f.Albums.GetCoverUrlAsync(Owner, adventure.Id));
        Assert.DoesNotContain(await f.Albums.GetAlbumsAsync(Owner, true), a => a.Title == "Secret");
    }

    private static FolderImportFile File(string path, byte[] bytes) => new(path, bytes.Length, _ => Task.FromResult<Stream>(new MemoryStream(bytes)));
}
