using System.Text;
using System.Text.Json;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Models.BoxieCloud;
using BoxieHub.Services;
using BoxieHub.Services.Albums;
using BoxieHub.Services.Family;
using BoxieHub.Services.Import;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Explicit, bounded acceptance tool. Default operation only reads cloud state.
// --append-test creates ONE three-second chapter on the least-used Creative Tonie;
// run only with household-owner authorization. Existing chapters must be preserved.
const string marker = "BoxieHub parity check 2026-12-20";
var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
var services = new ServiceCollection();
services.AddSingleton<IConfiguration>(config);
services.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
services.AddDataProtection().SetApplicationName("BoxieHub").PersistKeysToFileSystem(
    new DirectoryInfo(Environment.GetEnvironmentVariable("BOXIE_KEYS_DIRECTORY") ?? "/home/app/.local/share/BoxieHub/DataProtectionKeys")).DisableAutomaticKeyGeneration();
services.AddDbContextFactory<ApplicationDbContext>(o => o.UseNpgsql(config.GetConnectionString("DBConnection")));
services.AddBoxieCloudServices(config);
services.AddScoped<ITonieCredentialService, TonieCredentialService>();
services.AddScoped<IAlbumService, AlbumService>();
services.AddScoped<IFamilyService, FamilyService>();
services.AddScoped<IAlbumUploadService, AlbumUploadService>();
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var sp = scope.ServiceProvider;
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct = timeout.Token;
try
{
    await using var db = await sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync(ct);
    if (args is ["--check-imports"])
    {
        // Reproduce the owner's failed downloads without saving files or
        // retrying their production jobs. Never print URLs or query tokens.
        foreach (var source in new[] { ImportSource.YouTube, ImportSource.Podcast })
        {
            var failed = await db.ImportJobs.AsNoTracking()
                .Where(j => j.Source == source && j.Status == "Failed")
                .OrderByDescending(j => j.Id).FirstOrDefaultAsync(ct);
            if (failed is null) { Console.WriteLine($"IMPORT_SOURCE source={source} no_failed_job"); continue; }
            try
            {
                using var download = source == ImportSource.YouTube
                    ? await sp.GetRequiredService<IYouTubeImportService>().DownloadAudioAsync(failed.SourceUrl, ct: ct)
                    : await sp.GetRequiredService<IPodcastImportService>().DownloadEpisodeAsync(failed.SourceUrl, ct: ct);
                if (download.Length == 0) throw new InvalidOperationException("Empty download");
                Console.WriteLine($"IMPORT_DOWNLOAD_PASS source={source} bytes={download.Length}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"IMPORT_DOWNLOAD_FAILED source={source} type={ex.GetType().Name}");
                Environment.ExitCode = 2;
            }
        }
        return;
    }
    var credential = await db.TonieCredentials.AsNoTracking().SingleAsync(c => c.IsDefault, ct);
    var tonies = sp.GetRequiredService<ITonieService>();
    if (args.Length == 2 && args[0] == "--verify-job")
    {
        var job = await sp.GetRequiredService<IAlbumUploadService>().GetJobAsync(credential.UserId, int.Parse(args[1]), ct)
            ?? throw new InvalidOperationException("Job missing");
        var current = await tonies.GetCreativeTonieDetailsAsync(credential.UserId, job.HouseholdId, job.TonieId, true, ct);
        var chapters = current.Chapters ?? [];
        var before = job.BeforeChapters;
        // PATCH can regenerate existing IDs/file references. Check ordered
        // original content metadata; physical playback is a separate acceptance.
        if (chapters.Count != before.Count + 1 || !chapters.Take(before.Count).Select(c => (c.Title, c.Seconds)).SequenceEqual(before.Select(c => (c.Title, c.Seconds))))
            throw new InvalidOperationException("Existing chapters did not match the saved snapshot");
        if (chapters.Last().Title != marker) throw new InvalidOperationException("Test chapter missing");
        Console.WriteLine($"LIVE_JOB status={job.Status} tonie={current.Name} chapters_before={before.Count} chapters_after={chapters.Count} processing={current.Transcoding} errors={current.TranscodingErrors?.Count ?? 0}");
        if (job.Status != AlbumUploadStatus.Completed || current.Transcoding || current.TranscodingErrors?.Count > 0)
            Environment.ExitCode = 2;
        else Console.WriteLine("LIVE_APPEND_ORDERED_METADATA_PRESERVATION_PASS playback=requires_Toniebox");
        return;
    }
    var (list, stale) = await tonies.GetUserCreativeTonieAsync(credential.UserId, true, ct);
    if (stale || list.Count == 0) throw new InvalidOperationException("Fresh Tonie inventory unavailable");
    var details = new List<CreativeTonieDto>();
    foreach (var item in list) details.Add(await tonies.GetCreativeTonieDetailsAsync(credential.UserId, item.HouseholdId, item.Id, true, ct));
    details = details.OrderBy(t => t.SecondsPresent).ThenBy(t => t.ChaptersPresent).ThenBy(t => t.Id).ToList();
    foreach (var item in details) Console.WriteLine($"LIVE_INVENTORY name={item.Name} used_seconds={item.SecondsPresent} chapters={item.ChaptersPresent} processing={item.Transcoding}");
    if (args.Length == 0) return;
    if (args.Length != 1 || args[0] != "--append-test" || Environment.GetEnvironmentVariable("BOXIE_AUTHORIZE_BOUNDED_APPEND") != "least-used-tonie")
        throw new InvalidOperationException("Explicit bounded append authorization required");
    if (details.Any(t => t.Chapters?.Any(c => c.Title == marker) == true) ||
        await db.AlbumUploads.AnyAsync(j => j.UserId == credential.UserId && j.AlbumTitle == marker, ct))
        throw new InvalidOperationException("Acceptance marker already exists; inspect it instead of uploading again");
    var selected = details[0];
    if (selected.Transcoding || selected.SecondsRemaining < 3 || selected.ChaptersRemaining < 1 || selected.Chapters == null || selected.Chapters.Count != selected.ChaptersPresent)
        throw new InvalidOperationException("Least-used Tonie is not ready for a preserving append");
    using var audio = Chime();
    var library = sp.GetRequiredService<IMediaLibraryService>();
    var itemCreated = await library.AddToLibraryAsync(credential.UserId, audio, new MediaLibraryItemDto
    {
        Title = marker, Description = "Authorized three-second acceptance chime. Safe to remove after checking Toniebox playback.",
        DurationSeconds = 3, FileSizeBytes = audio.Length, ContentType = "audio/wav", OriginalFileName = "boxiehub-parity-check.wav"
    }, StorageProvider.Database, ct: ct);
    var album = await sp.GetRequiredService<IAlbumService>().SaveAlbumAsync(credential.UserId, null, marker,
        "Bounded live acceptance: one quiet three-second chime, appended to the least-used Tonie.", null, false, 0, [itemCreated.Id], ct: ct);
    var uploads = sp.GetRequiredService<IAlbumUploadService>();
    var preview = await uploads.PreviewAsync(credential.UserId, album.Id, selected.HouseholdId, selected.Id, AlbumUploadMode.Append, ct: ct);
    if (preview.Fingerprint != AlbumUploadService.ContentFingerprint(selected)) throw new InvalidOperationException("Tonie changed since selection");
    var queued = await uploads.ConfirmAsync(credential.UserId, preview, Guid.NewGuid(), ct);
    Console.WriteLine($"LIVE_APPEND_QUEUED job={queued.Id} tonie={selected.Name} existing_chapters={selected.Chapters.Count} test_seconds=3");
}
catch (Exception ex)
{
    Console.WriteLine("LIVE_ACCEPTANCE_FAILED type=" + ex.GetType().Name);
    Environment.ExitCode = 1;
}

static MemoryStream Chime()
{
    const int rate = 16000, seconds = 3;
    var stream = new MemoryStream();
    using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
    {
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + rate * seconds * 2);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
        writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(rate * seconds * 2);
        for (var i = 0; i < rate * seconds; i++)
        {
            var t = (double)i / rate;
            var envelope = Math.Min(1, t * 20) * Math.Max(0, 1 - t / seconds);
            writer.Write((short)(1600 * envelope * Math.Sin(2 * Math.PI * 523.25 * t)));
        }
    }
    stream.Position = 0;
    return stream;
}
