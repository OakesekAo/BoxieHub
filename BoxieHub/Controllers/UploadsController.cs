using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using BoxieHub.Services.Family;

namespace BoxieHub.Controllers
{
    [Route("uploads")]
    [ApiController]
    public class UploadsController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly IFileStorageService _fileStorageService;
        private readonly ILogger<UploadsController> _logger;

        public UploadsController(
            ApplicationDbContext context,
            IFileStorageService fileStorageService,
            ILogger<UploadsController> logger)
        {
            _context = context;
            _fileStorageService = fileStorageService;
            _logger = logger;
        }

        [HttpGet("{id:guid}")]
        // Resource authorization below also supports the restricted listener cookie.
        [AllowAnonymous]
        public async Task<IActionResult> GetImage(Guid id)
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return Unauthorized();
            var households = _context.HouseholdMembers.Where(m => m.UserId == userId).Select(m => m.HouseholdId);
            var allowed = await _context.MediaLibraryItems.AnyAsync(m => m.FileUploadId == id && m.UserId == userId)
                || await _context.Albums.AnyAsync(a => a.CoverId == id && a.UserId == userId)
                || await _context.Characters.AnyAsync(c => c.CustomImageId == id && c.HouseholdId.HasValue && households.Contains(c.HouseholdId.Value))
                || await _context.ContentItems.AnyAsync(c => c.UploadId == id && households.Contains(c.HouseholdId));
            if (User.FindFirstValue(FamilyAuthorization.ProfileClaim) is string listener)
            {
                if (!int.TryParse(listener, out var profileId) ||
                    !await _context.FamilyProfiles.AnyAsync(p => p.Id == profileId && p.UserId == userId))
                    return NotFound();
                var albums = await _context.Albums.Where(a => a.UserId == userId)
                    .Select(a => new { a.Id, a.ParentId, a.Hidden, a.CoverId, a.CreditPrice }).ToListAsync();
                var hidden = albums.Where(a => a.Hidden).Select(a => a.Id).ToHashSet();
                bool changed;
                do
                {
                    changed = false;
                    foreach (var album in albums.Where(a => a.ParentId.HasValue && hidden.Contains(a.ParentId.Value)))
                        changed |= hidden.Add(album.Id);
                } while (changed);
                var visible = albums.Where(a => !hidden.Contains(a.Id)).ToList();
                var visibleIds = visible.Select(a => a.Id).ToList();
                if (await _context.FamilySettings.AnyAsync(s => s.UserId == userId && s.ShopEnabled))
                {
                    var unlocked = await _context.AlbumUnlocks.Where(u => u.FamilyProfileId == profileId).Select(u => u.AlbumId).ToListAsync();
                    visibleIds = visible.Where(a => a.CreditPrice == 0 || unlocked.Contains(a.Id)).Select(a => a.Id).ToList();
                }
                allowed = visible.Any(a => a.CoverId == id) ||
                    await _context.AlbumTracks.AnyAsync(t => visibleIds.Contains(t.AlbumId) &&
                        t.MediaLibraryItem.UserId == userId && t.MediaLibraryItem.FileUploadId == id) ||
                    await _context.ProfileTonies.AnyAsync(t => t.FamilyProfileId == profileId &&
                        t.Character.CustomImageId == id && t.Character.HouseholdId.HasValue && households.Contains(t.Character.HouseholdId.Value));
            }
            if (!allowed)
                return NotFound();

            FileUpload? fileUpload = await _context.FileUploads.FirstOrDefaultAsync(i => i.Id == id);

            if (fileUpload == null)
            {
                _logger.LogWarning("File upload {FileId} not found", id);
                return NotFound();
            }

            // Check if file is stored in database (legacy)
            if (fileUpload.Data != null)
            {
                _logger.LogDebug("Serving file {FileId} from database", id);
                return File(fileUpload.Data, fileUpload.ContentType!, enableRangeProcessing: true);
            }

            // File is in external storage (S3, Dropbox, GDrive)
            if (string.IsNullOrEmpty(fileUpload.StoragePath))
            {
                _logger.LogError("File {FileId} has no data and no storage path", id);
                return NotFound("File data not available");
            }

            try
            {
                _logger.LogDebug("Downloading file {FileId} from {Provider}: {StoragePath}", 
                    id, fileUpload.Provider, fileUpload.StoragePath);

                // Download from external storage
                var stream = await _fileStorageService.DownloadFileAsync(
                    fileUpload.StoragePath,
                    fileUpload.UserStorageAccountId);

                _logger.LogDebug("Successfully downloaded file {FileId} from {Provider}", 
                    id, fileUpload.Provider);

                // Return as file stream
                return File(stream, fileUpload.ContentType!, enableRangeProcessing: true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to download file {FileId} from {Provider}: {StoragePath}", 
                    id, fileUpload.Provider, fileUpload.StoragePath);
                return StatusCode(500, "Failed to retrieve file from storage");
            }
        }
    }
}
