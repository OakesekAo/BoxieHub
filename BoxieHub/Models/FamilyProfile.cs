using System.ComponentModel.DataAnnotations;

namespace BoxieHub.Models;

public class FamilyProfile
{
    public int Id { get; set; }
    [MaxLength(450)] public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }
    [Required, MaxLength(80)] public string Name { get; set; } = "";
    [MaxLength(16)] public string Avatar { get; set; } = "🐻";
    public int Credits { get; set; }
    public Guid Revision { get; set; } = Guid.NewGuid();
    public List<ProfileTonie> Tonies { get; set; } = [];
}

public class ProfileTonie
{
    public int Id { get; set; }
    public int FamilyProfileId { get; set; }
    public FamilyProfile FamilyProfile { get; set; } = null!;
    public int CharacterId { get; set; }
    public Character Character { get; set; } = null!;
}

public class FamilySettings
{
    [Key, MaxLength(450)] public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }
    public bool ShopEnabled { get; set; }
}

public class CreditEntry
{
    public int Id { get; set; }
    public int FamilyProfileId { get; set; }
    public FamilyProfile FamilyProfile { get; set; } = null!;
    public int Amount { get; set; }
    public int Balance { get; set; }
    [MaxLength(200)] public string Reason { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
}

public class FamilyVoucher
{
    public int Id { get; set; }
    [MaxLength(450)] public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }
    [MaxLength(32)] public string Code { get; set; } = "";
    public int Amount { get; set; }
    public DateTimeOffset? Redeemed { get; set; }
    public int? RedeemedById { get; set; }
    public Guid Revision { get; set; } = Guid.NewGuid();
}

public class AlbumUnlock
{
    public int Id { get; set; }
    public int FamilyProfileId { get; set; }
    public FamilyProfile FamilyProfile { get; set; } = null!;
    public int AlbumId { get; set; }
    public Album Album { get; set; } = null!;
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
}
