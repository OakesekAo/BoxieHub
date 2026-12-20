using BoxieHub.Client.Models.Enums;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Models.BoxieCloud;
using BoxieHub.Services;
using BoxieHub.Services.Albums;
using BoxieHub.Services.BoxieCloud;
using BoxieHub.Services.Family;
using BoxieHub.Services.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace BoxieHub.Tests.Fixtures;

public sealed class ParityFixture : IAsyncDisposable
{
    public const string Owner = "parity-owner";
    public IDbContextFactory<ApplicationDbContext> Factory { get; }
    public IAlbumService Albums { get; }
    public IFamilyService Family { get; }
    public IAlbumUploadService Uploads { get; }
    public Mock<ITonieService> Tonies { get; } = new();
    public Mock<IBoxieCloudClient> Cloud { get; } = new();
    public Mock<IFileStorageService> Storage { get; } = new();
    public ServiceProvider Provider { get; }
    public CreativeTonieDto Current { get; set; } = new()
    {
        Id = "tonie", HouseholdId = "home", Name = "Bear", ImageUrl = "/bear.png", ChaptersPresent = 1,
        ChaptersRemaining = 98, SecondsPresent = 60, SecondsRemaining = 5340,
        Chapters = [new ChapterDto { Id = "old", Title = "Existing story", Seconds = 60, File = "old-file" }]
    };
    public bool TranscodeAfterPatch { get; set; }
    public bool ReassignEveryChapter { get; set; }

    public ParityFixture(DbContextOptions<ApplicationDbContext>? options = null)
    {
        options ??= new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var factory = new Mock<IDbContextFactory<ApplicationDbContext>>();
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => new ApplicationDbContext(options));
        Factory = factory.Object;
        Albums = new AlbumService(Factory);
        Family = new FamilyService(Factory, Albums);
        Tonies.Setup(t => t.GetCreativeTonieDetailsAsync(Owner, "home", "tonie", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Current);
        Cloud.Setup(c => c.StageAudioAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Guid.NewGuid().ToString());
        Cloud.Setup(c => c.PatchCreativeTonieAsync(It.IsAny<string>(), It.IsAny<string>(), "home", "tonie",
            It.IsAny<string>(), It.IsAny<List<ChapterDto>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string u, string p, string h, string t, string n, List<ChapterDto> chapters, CancellationToken ct) =>
            {
                Current = new CreativeTonieDto
                {
                    Id = t, HouseholdId = h, Name = n, ImageUrl = "", Transcoding = TranscodeAfterPatch,
                    ChaptersPresent = chapters.Count, ChaptersRemaining = 99 - chapters.Count,
                    SecondsPresent = chapters.Sum(c => c.Seconds), SecondsRemaining = 5400 - chapters.Sum(c => c.Seconds),
                    Chapters = chapters.Select((c, i) => new ChapterDto { Id = ReassignEveryChapter ? Guid.NewGuid().ToString() : c.Id == "old" ? "old" : $"server-{i}",
                        Title = c.Title, File = c.File, Seconds = c.Seconds, Transcoding = TranscodeAfterPatch }).ToList()
                };
                return Current;
            });
        Uploads = new AlbumUploadService(Factory, Albums, Tonies.Object, Family);
        var credentials = new Mock<ITonieCredentialService>();
        credentials.Setup(c => c.GetUnprotectedCredentialsAsync(Owner)).ReturnsAsync(("test", "not-a-real-password"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Factory);
        services.AddSingleton(Albums);
        services.AddSingleton(Family);
        services.AddSingleton(Uploads);
        services.AddSingleton(Tonies.Object);
        services.AddSingleton(Cloud.Object);
        services.AddSingleton(Storage.Object);
        services.AddSingleton(credentials.Object);
        services.AddSingleton<AlbumUploadProcessor>();
        Provider = services.BuildServiceProvider();
    }

    public async Task SeedAsync()
    {
        await using var db = await Factory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new ApplicationUser { Id = Owner, Name = "Parent", UserName = "parent@example.invalid" });
        db.Users.Add(new ApplicationUser { Id = "other", Name = "Other", UserName = "other@example.invalid" });
        var home = new Household { ExternalId = "home", Name = "Home", Created = DateTimeOffset.UtcNow };
        home.Members.Add(new HouseholdMember { UserId = Owner, Created = DateTimeOffset.UtcNow });
        db.Households.Add(home);
        db.Characters.Add(new Character { Id = 1, Name = "Bear", ExternalCharacterId = "tonie", Household = home,
            Type = CharacterType.Creative, Created = DateTimeOffset.UtcNow });
        for (var i = 1; i <= 3; i++)
        {
            var file = new FileUpload { Id = Guid.NewGuid(), ContentType = "audio/mpeg", Data = [1, 2, 3], FileCategory = "Audio" };
            db.MediaLibraryItems.Add(new MediaLibraryItem { Id = i, UserId = Owner, Title = $"Track {i}",
                DurationSeconds = 120, ContentType = "audio/mpeg", FileUpload = file });
        }
        db.MediaLibraryItems.Add(new MediaLibraryItem { Id = 4, UserId = "other", Title = "Other private track",
            FileUpload = new FileUpload { Id = Guid.NewGuid(), ContentType = "audio/mpeg", Data = [1, 2, 3] } });
        await db.SaveChangesAsync();
    }

    public Task<Album> AlbumAsync(params int[] ids) => Albums.SaveAlbumAsync(Owner, null, "Adventure", null, null, false, 0, ids);
    public async Task<AlbumUpload> QueueAsync(AlbumUploadMode mode = AlbumUploadMode.Append, int? profileId = null)
    {
        var album = await AlbumAsync(2, 1);
        var preview = await Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", mode, profileId);
        return await Uploads.ConfirmAsync(Owner, preview, Guid.NewGuid());
    }
    public Task ProcessAsync(int id) => Provider.GetRequiredService<AlbumUploadProcessor>().ProcessAsync(id);
    public async ValueTask DisposeAsync() => await Provider.DisposeAsync();
}
