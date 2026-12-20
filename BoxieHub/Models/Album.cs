using System.ComponentModel.DataAnnotations;

namespace BoxieHub.Models;

public class Album
{
    public int Id { get; set; }
    [MaxLength(450)] public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }
    [Required, MaxLength(200)] public string Title { get; set; } = "";
    [MaxLength(1000)] public string? Description { get; set; }
    public int? ParentId { get; set; }
    public Album? Parent { get; set; }
    public Guid? CoverId { get; set; }
    public FileUpload? Cover { get; set; }
    public bool Hidden { get; set; }
    public int CreditPrice { get; set; }
    public Guid Revision { get; set; } = Guid.NewGuid();
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public List<AlbumTrack> Tracks { get; set; } = [];
}

public class AlbumTrack
{
    public int Id { get; set; }
    public int AlbumId { get; set; }
    public Album Album { get; set; } = null!;
    public int MediaLibraryItemId { get; set; }
    public MediaLibraryItem MediaLibraryItem { get; set; } = null!;
    public int Position { get; set; }
}
