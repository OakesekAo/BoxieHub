using BoxieHub.Data;
using BoxieHub.Services.Sync;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace BoxieHub.Controllers;

/// <summary>
/// API endpoints for managing sync jobs and applying assignments to devices.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class SyncController : ControllerBase
{
    private readonly ISyncJobService _syncJobService;
    private readonly ApplicationDbContext _dbContext;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<SyncController> _logger;

    public SyncController(
        ISyncJobService syncJobService, 
        ApplicationDbContext dbContext,
        IWebHostEnvironment environment,
        ILogger<SyncController> logger)
    {
        _syncJobService = syncJobService ?? throw new ArgumentNullException(nameof(syncJobService));
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Applies a content assignment to a device immediately.
    /// Creates a sync job that pushes the assigned content to the device via BoxieCloud.
    /// </summary>
    /// <param name="deviceId">The device ID to sync to.</param>
    /// <param name="assignmentId">The content assignment ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created sync job with status.</returns>
    [HttpPost("{deviceId}/apply/{assignmentId}")]
    public async Task<IActionResult> ApplyAsync(int deviceId, int assignmentId, CancellationToken cancellationToken)
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return Unauthorized();
            if (!await _dbContext.Devices.AnyAsync(d => d.Id == deviceId
                && _dbContext.HouseholdMembers.Any(m => m.HouseholdId == d.HouseholdId && m.UserId == userId), cancellationToken))
                return NotFound();
            
            // Load the assignment to get the content item and upload
            var assignment = await _dbContext.ContentAssignments
                .Include(a => a.ContentItem)
                    .ThenInclude(c => c.Upload)
                .FirstOrDefaultAsync(a => a.Id == assignmentId && a.DeviceId == deviceId, cancellationToken);
            
            if (assignment == null)
            {
                return NotFound(new { error = $"Assignment {assignmentId} not found for device {deviceId}" });
            }
            
            if (assignment.ContentItem?.Upload == null)
            {
                return BadRequest(new { error = "Content item has no associated file upload" });
            }
            
            // Get audio file path
            var audioFilePath = Path.Combine(
                _environment.WebRootPath ?? _environment.ContentRootPath,
                "files",
                "audio",
                assignment.ContentItem.UploadId.ToString());
            
            if (!System.IO.File.Exists(audioFilePath))
            {
                return NotFound(new { error = $"Audio file not found at {audioFilePath}" });
            }
            
            // Open file stream and execute sync
            using var fileStream = System.IO.File.OpenRead(audioFilePath);
            var job = await _syncJobService.ExecuteSyncAsync(deviceId, assignmentId, fileStream, userId, cancellationToken);
            
            return Ok(job);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Apply request failed: {Message}", ex.Message);
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Apply request failed with unexpected error");
            return StatusCode(500, new { error = "Sync operation failed", details = ex.Message });
        }
    }

    /// <summary>
    /// Gets the status of a specific sync job.
    /// </summary>
    /// <param name="jobId">The job ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sync job details, or 404 if not found.</returns>
    [HttpGet("jobs/{jobId}")]
    public async Task<IActionResult> GetJobAsync(int jobId, CancellationToken cancellationToken)
    {
        var job = await _syncJobService.GetJobAsync(jobId, cancellationToken);
        if (job == null)
            return NotFound(new { error = "Sync job not found" });
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId) || !await _dbContext.HouseholdMembers.AnyAsync(
            m => m.HouseholdId == job.HouseholdId && m.UserId == userId, cancellationToken))
            return NotFound();

        return Ok(job);
    }

    /// <summary>
    /// Gets all sync jobs for a household.
    /// </summary>
    /// <param name="householdId">The household ID.</param>
    /// <param name="limit">Maximum number of results (optional, default 50).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of sync jobs ordered by most recent first.</returns>
    [HttpGet("households/{householdId}/jobs")]
    public async Task<IActionResult> GetJobsAsync(int householdId, [FromQuery] int? limit = null, CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId) || !await _dbContext.HouseholdMembers.AnyAsync(
            m => m.HouseholdId == householdId && m.UserId == userId, cancellationToken))
            return NotFound();
        var jobs = await _syncJobService.GetJobsAsync(householdId, Math.Clamp(limit ?? 50, 1, 200), cancellationToken);
        return Ok(jobs);
    }
}
