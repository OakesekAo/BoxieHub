using System.Security.Cryptography;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services.Albums;
using Microsoft.EntityFrameworkCore;

namespace BoxieHub.Services.Family;

public interface IFamilyService
{
    Task<List<FamilyProfile>> GetProfilesAsync(string userId, CancellationToken ct = default);
    Task<FamilyProfile> SaveProfileAsync(string userId, int? id, string name, string avatar, IReadOnlyList<int> characterIds, CancellationToken ct = default);
    Task<List<Character>> GetAvailableToniesAsync(string userId, CancellationToken ct = default);
    Task<bool> IsShopEnabledAsync(string userId, CancellationToken ct = default);
    Task SetShopEnabledAsync(string userId, bool enabled, CancellationToken ct = default);
    Task GrantCreditsAsync(string userId, int profileId, int amount, string reason, CancellationToken ct = default);
    Task<FamilyVoucher> CreateVoucherAsync(string userId, int amount, CancellationToken ct = default);
    Task RedeemVoucherAsync(string userId, int profileId, string code, CancellationToken ct = default);
    Task PurchaseAlbumAsync(string userId, int profileId, int albumId, CancellationToken ct = default);
    Task<List<CreditEntry>> GetLedgerAsync(string userId, int profileId, CancellationToken ct = default);
    Task<HashSet<int>> GetUnlockedAlbumsAsync(string userId, int profileId, CancellationToken ct = default);
    Task ValidateSelectionAsync(string userId, int profileId, int albumId, string householdId, string tonieId, CancellationToken ct = default);
}

public class FamilyService(IDbContextFactory<ApplicationDbContext> factory, IAlbumService albums) : IFamilyService
{
    public static readonly string[] Avatars = ["🐻", "🦊", "🐰", "🦁", "🐼", "🐸", "🦄", "🚀"];

    public async Task<List<FamilyProfile>> GetProfilesAsync(string userId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.FamilyProfiles.AsNoTracking().Include(p => p.Tonies).ThenInclude(t => t.Character).ThenInclude(c => c.Household)
            .Where(p => p.UserId == userId).OrderBy(p => p.Name).ToListAsync(ct);
    }

    public async Task<List<Character>> GetAvailableToniesAsync(string userId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Characters.AsNoTracking().Include(c => c.Household)
            .Where(c => c.Type == Client.Models.Enums.CharacterType.Creative && c.Household!.Members.Any(m => m.UserId == userId))
            .OrderBy(c => c.Name).ToListAsync(ct);
    }

    public async Task<FamilyProfile> SaveProfileAsync(string userId, int? id, string name, string avatar, IReadOnlyList<int> characterIds, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80 || !Avatars.Contains(avatar))
            throw new WorkflowException("Enter a name and choose an avatar.");
        var allowed = await GetAvailableToniesAsync(userId, ct);
        if (characterIds.Distinct().Count() != characterIds.Count || characterIds.Any(c => allowed.All(a => a.Id != c)))
            throw new WorkflowException("Choose Tonies from your household.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var profile = id.HasValue ? await OwnedProfile(db, userId, id.Value, ct)
            : new FamilyProfile { UserId = userId };
        if (id.HasValue) await db.Entry(profile).Collection(p => p.Tonies).LoadAsync(ct);
        db.ProfileTonies.RemoveRange(profile.Tonies.Where(t => !characterIds.Contains(t.CharacterId)));
        foreach (var characterId in characterIds.Where(c => profile.Tonies.All(t => t.CharacterId != c)))
            profile.Tonies.Add(new ProfileTonie { CharacterId = characterId });
        profile.Name = name.Trim();
        profile.Avatar = avatar;
        profile.Revision = Guid.NewGuid();
        if (!id.HasValue) db.FamilyProfiles.Add(profile);
        await SaveSafely(db, ct);
        return profile;
    }

    public async Task<bool> IsShopEnabledAsync(string userId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.FamilySettings.AnyAsync(s => s.UserId == userId && s.ShopEnabled, ct);
    }

    public async Task SetShopEnabledAsync(string userId, bool enabled, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var settings = await db.FamilySettings.FindAsync([userId], ct);
        if (settings == null) db.FamilySettings.Add(new FamilySettings { UserId = userId, ShopEnabled = enabled });
        else settings.ShopEnabled = enabled;
        await db.SaveChangesAsync(ct);
    }

    public async Task GrantCreditsAsync(string userId, int profileId, int amount, string reason, CancellationToken ct = default)
    {
        ValidateAmount(amount);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 180)
            throw new WorkflowException("Describe what these credits were earned for.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var profile = await OwnedProfile(db, userId, profileId, ct);
        AddEntry(db, profile, amount, reason.Trim());
        await SaveSafely(db, ct);
    }

    public async Task<FamilyVoucher> CreateVoucherAsync(string userId, int amount, CancellationToken ct = default)
    {
        ValidateAmount(amount);
        await using var db = await factory.CreateDbContextAsync(ct);
        var voucher = new FamilyVoucher { UserId = userId, Amount = amount, Code = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)) };
        db.FamilyVouchers.Add(voucher);
        await db.SaveChangesAsync(ct);
        return voucher;
    }

    public async Task RedeemVoucherAsync(string userId, int profileId, string code, CancellationToken ct = default)
    {
        if (!await IsShopEnabledAsync(userId, ct)) throw new WorkflowException("The family shop is turned off.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var profile = await OwnedProfile(db, userId, profileId, ct);
        var normalized = code.Trim().Replace("-", "").ToUpperInvariant();
        var voucher = await db.FamilyVouchers.SingleOrDefaultAsync(v => v.UserId == userId && v.Code == normalized, ct);
        if (voucher == null || voucher.Redeemed.HasValue)
            throw new WorkflowException("This voucher is unavailable or has already been used.");
        voucher.Redeemed = DateTimeOffset.UtcNow;
        voucher.RedeemedById = profile.Id;
        voucher.Revision = Guid.NewGuid();
        AddEntry(db, profile, voucher.Amount, "Voucher redeemed");
        await SaveSafely(db, ct);
    }

    public async Task PurchaseAlbumAsync(string userId, int profileId, int albumId, CancellationToken ct = default)
    {
        if (!await IsShopEnabledAsync(userId, ct)) throw new WorkflowException("The family shop is turned off.");
        var album = (await albums.GetAlbumsAsync(userId, true, ct)).Find(a => a.Id == albumId)
            ?? throw new WorkflowException("Album not available.");
        if (album.Tracks.Count == 0) throw new WorkflowException("This album has no tracks yet.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var profile = await OwnedProfile(db, userId, profileId, ct);
        if (await db.AlbumUnlocks.AnyAsync(u => u.FamilyProfileId == profileId && u.AlbumId == albumId, ct)) return;
        if (profile.Credits < album.CreditPrice) throw new WorkflowException("Earn or redeem more credits to unlock this album.");
        AddEntry(db, profile, -album.CreditPrice, $"Unlocked {album.Title}"[..Math.Min(200, album.Title.Length + 9)]);
        db.AlbumUnlocks.Add(new AlbumUnlock { FamilyProfileId = profileId, AlbumId = albumId });
        await SaveSafely(db, ct);
    }

    public async Task<HashSet<int>> GetUnlockedAlbumsAsync(string userId, int profileId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        _ = await OwnedProfile(db, userId, profileId, ct);
        return (await db.AlbumUnlocks.Where(u => u.FamilyProfileId == profileId).Select(u => u.AlbumId).ToListAsync(ct)).ToHashSet();
    }

    public async Task<List<CreditEntry>> GetLedgerAsync(string userId, int profileId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        _ = await OwnedProfile(db, userId, profileId, ct);
        return await db.CreditEntries.AsNoTracking().Where(e => e.FamilyProfileId == profileId)
            .OrderByDescending(e => e.Created).ThenByDescending(e => e.Id).Take(100).ToListAsync(ct);
    }

    public async Task ValidateSelectionAsync(string userId, int profileId, int albumId, string householdId, string tonieId, CancellationToken ct = default)
    {
        var visible = await albums.GetAlbumsAsync(userId, true, ct);
        if (visible.All(a => a.Id != albumId)) throw new WorkflowException("Album not available to this profile.");
        await using var db = await factory.CreateDbContextAsync(ct);
        _ = await OwnedProfile(db, userId, profileId, ct);
        if (!await db.ProfileTonies.AnyAsync(t => t.FamilyProfileId == profileId &&
            t.Character.ExternalCharacterId == tonieId && t.Character.Household!.ExternalId == householdId &&
            t.Character.Household.Members.Any(m => m.UserId == userId), ct))
            throw new WorkflowException("Choose a Tonie assigned to this profile.");
        var album = visible.Single(a => a.Id == albumId);
        if (await IsShopEnabledAsync(userId, ct) && album.CreditPrice > 0 &&
            !await db.AlbumUnlocks.AnyAsync(u => u.FamilyProfileId == profileId && u.AlbumId == albumId, ct))
            throw new WorkflowException("Unlock this album in the family shop first.");
    }

    private static async Task<FamilyProfile> OwnedProfile(ApplicationDbContext db, string userId, int id, CancellationToken ct) =>
        await db.FamilyProfiles.SingleOrDefaultAsync(p => p.Id == id && p.UserId == userId, ct)
            ?? throw new WorkflowException("Profile not found.");

    private static void ValidateAmount(int amount)
    {
        if (amount is < 1 or > 100000) throw new WorkflowException("Choose between 1 and 100,000 credits.");
    }

    private static void AddEntry(ApplicationDbContext db, FamilyProfile profile, int amount, string reason)
    {
        profile.Credits = checked(profile.Credits + amount);
        profile.Revision = Guid.NewGuid();
        db.CreditEntries.Add(new CreditEntry { FamilyProfileId = profile.Id, Amount = amount, Balance = profile.Credits, Reason = reason });
    }

    private static async Task SaveSafely(ApplicationDbContext db, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new WorkflowException("This profile changed during your request. Refresh and try again."); }
    }
}
