using System.Security.Cryptography;
using System.Text;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BoxieHub.Controllers;

/// <summary>Optional read-only bridge for the household catalogue; never uses browser cookies.</summary>
[ApiController, AllowAnonymous, Route("integration/audio")]
public class AudioCatalogueController(
    ApplicationDbContext db, IConfiguration configuration, IFileStorageService storage) : ControllerBase
{
    private string? Owner()
    {
        var owner = configuration["AudioCatalogue:OwnerId"];
        var secret = configuration["AudioCatalogue:Token"];
        var supplied = Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(owner) || secret is null || secret.Length < 32 ||
            !supplied.StartsWith("Bearer ", StringComparison.Ordinal))
            return null;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(secret)),
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied[7..]))) ? owner : null;
    }

    [HttpGet]
    public async Task<IActionResult> List(int after = 0, CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        var owner = Owner();
        if (owner is null) return Unauthorized();
        if (after < 0) return BadRequest();
        // Project metadata only: browsing never loads the database audio blobs.
        var items = await db.MediaLibraryItems.AsNoTracking()
            .Where(m => m.UserId == owner && m.Id > after && m.ContentType.StartsWith("audio/"))
            .OrderBy(m => m.Id).Take(200)
            .Select(m => new { m.Id, m.Title, m.FileUploadId, m.ContentType,
                m.FileSizeBytes, m.OriginalFileName, m.DurationSeconds }).ToListAsync(ct);
        return Ok(new { scope = owner, items, next = items.Count == 200 ? (int?)items[^1].Id : null });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Read(int id, CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var owner = Owner();
        if (owner is null) return Unauthorized();
        var item = await db.MediaLibraryItems.AsNoTracking()
            .Where(m => m.Id == id && m.UserId == owner && m.ContentType.StartsWith("audio/"))
            .Select(m => new { m.FileUploadId, m.ContentType }).SingleOrDefaultAsync(ct);
        if (item is null) return NotFound();
        // A stale parent review cannot authorize a replacement file between scans.
        var revision = $"\"{item.FileUploadId:N}\"";
        if (Request.Headers.IfMatch.ToString() != revision)
            return StatusCode(StatusCodes.Status412PreconditionFailed);
        var file = await db.FileUploads.AsNoTracking().SingleOrDefaultAsync(f => f.Id == item.FileUploadId, ct);
        if (file is null) return NotFound();
        Response.Headers.ETag = revision;
        if (file.Provider == StorageProvider.Database)
            return file.Data is null ? NotFound() : File(file.Data, item.ContentType, enableRangeProcessing: true);
        if (string.IsNullOrEmpty(file.StoragePath)) return NotFound();
        var stream = await storage.DownloadFileAsync(file.StoragePath, file.UserStorageAccountId, ct);
        return File(stream, item.ContentType, enableRangeProcessing: stream.CanSeek);
    }
}
