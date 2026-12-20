using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using BoxieHub.Models.BoxieCloud;

namespace BoxieHub.Models;

public enum AlbumUploadStatus { Pending, Staging, Applying, Transcoding, Completed, Failed, NeedsReview, Cancelled }
public enum AlbumUploadMode { Append, Replace }

public class AlbumUpload
{
    public int Id { get; set; }
    [MaxLength(450)] public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }
    public int AlbumId { get; set; }
    public Album Album { get; set; } = null!;
    public int? FamilyProfileId { get; set; }
    public FamilyProfile? FamilyProfile { get; set; }
    [MaxLength(100)] public string HouseholdId { get; set; } = "";
    [MaxLength(100)] public string TonieId { get; set; } = "";
    [MaxLength(200)] public string AlbumTitle { get; set; } = "";
    [MaxLength(256)] public string TonieName { get; set; } = "";
    public AlbumUploadMode Mode { get; set; }
    public AlbumUploadStatus Status { get; set; }
    public Guid AlbumRevision { get; set; }
    public string BeforeChaptersJson { get; set; } = "[]";
    public string TracksJson { get; set; } = "[]";
    public int Progress { get; set; }
    [MaxLength(500)] public string Message { get; set; } = "Waiting to upload";
    public bool CancelRequested { get; set; }
    public Guid RequestId { get; set; }
    public Guid Revision { get; set; } = Guid.NewGuid();
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Modified { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Completed { get; set; }
    [NotMapped] public bool IsActive => Status is AlbumUploadStatus.Pending or AlbumUploadStatus.Staging
        or AlbumUploadStatus.Applying or AlbumUploadStatus.Transcoding;
    [NotMapped] public List<AlbumUploadTrack> Tracks => JsonSerializer.Deserialize<List<AlbumUploadTrack>>(TracksJson) ?? [];
    [NotMapped] public List<ChapterDto> BeforeChapters => JsonSerializer.Deserialize<List<ChapterDto>>(BeforeChaptersJson) ?? [];
}

public record AlbumUploadTrack(int LibraryItemId, Guid FileId, string Title, float Seconds, string ChapterId, string? CloudFileId = null);

public record AlbumUploadPreview(Album Album, CreativeTonieDto Tonie, AlbumUploadMode Mode,
    int? ProfileId, string Fingerprint, float TotalSeconds, int TotalChapters);
