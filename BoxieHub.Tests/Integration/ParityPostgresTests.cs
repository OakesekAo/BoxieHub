using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services;
using BoxieHub.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NUnit.Framework;
using static BoxieHub.Tests.Fixtures.ParityFixture;

namespace BoxieHub.Tests.Integration;

/// <summary>Runs only against newly created, uniquely named disposable PostgreSQL databases.</summary>
[TestFixture, Category("PostgresParity"), NonParallelizable]
public class ParityPostgresTests
{
    private ParityFixture f = null!;
    private readonly TwoWriters barrier = new();
    private string connection = "";

    [SetUp]
    public async Task SetUp()
    {
        var baseConnection = Environment.GetEnvironmentVariable("BOXIE_PARITY_POSTGRES");
        if (string.IsNullOrWhiteSpace(baseConnection)) Assert.Ignore("Set BOXIE_PARITY_POSTGRES to a test PostgreSQL server with database-creation permission.");
        var builder = new NpgsqlConnectionStringBuilder(baseConnection) { Database = $"boxie_parity_test_{Guid.NewGuid():N}" };
        connection = builder.ConnectionString;
        barrier.Reset();
        f = new ParityFixture(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).AddInterceptors(barrier).Options);
        await using (var migrated = await f.Factory.CreateDbContextAsync())
            await migrated.Database.MigrateAsync();
        await f.SeedAsync();
    }

    [TearDown]
    public async Task TearDown()
    {
        if (f == null) return;
        await using var db = await f.Factory.CreateDbContextAsync();
        if (!new NpgsqlConnectionStringBuilder(connection).Database!.StartsWith("boxie_parity_test_", StringComparison.Ordinal))
            throw new InvalidOperationException("Refusing to remove a database outside the disposable parity test prefix.");
        await db.Database.EnsureDeletedAsync();
        await f.DisposeAsync();
    }

    [Test]
    public async Task ConcurrentVoucherRedemptionCreditsOnlyOneProfile()
    {
        await f.Family.SetShopEnabledAsync(Owner, true);
        var a = await f.Family.SaveProfileAsync(Owner, null, "A", "🐻", []);
        var b = await f.Family.SaveProfileAsync(Owner, null, "B", "🦊", []);
        var voucher = await f.Family.CreateVoucherAsync(Owner, 7);
        barrier.Enabled = true;
        var outcomes = await Task.WhenAll(Attempt(() => f.Family.RedeemVoucherAsync(Owner, a.Id, voucher.Code)),
            Attempt(() => f.Family.RedeemVoucherAsync(Owner, b.Id, voucher.Code)));
        Assert.That(outcomes.Count(x => x), Is.EqualTo(1));
        Assert.That((await f.Family.GetProfilesAsync(Owner)).Sum(p => p.Credits), Is.EqualTo(7));
        await using var db = await f.Factory.CreateDbContextAsync();
        Assert.That(await db.CreditEntries.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task ConcurrentPurchasesCannotOverspendOrLeaveAnUnpaidUnlock()
    {
        await f.Family.SetShopEnabledAsync(Owner, true);
        var p = await f.Family.SaveProfileAsync(Owner, null, "A", "🐻", []);
        await f.Family.GrantCreditsAsync(Owner, p.Id, 5, "Earned");
        var a = await f.Albums.SaveAlbumAsync(Owner, null, "First", null, null, false, 4, [1]);
        var b = await f.Albums.SaveAlbumAsync(Owner, null, "Second", null, null, false, 4, [2]);
        barrier.Enabled = true;
        var outcomes = await Task.WhenAll(Attempt(() => f.Family.PurchaseAlbumAsync(Owner, p.Id, a.Id)),
            Attempt(() => f.Family.PurchaseAlbumAsync(Owner, p.Id, b.Id)));
        Assert.That(outcomes.Count(x => x), Is.EqualTo(1));
        Assert.That((await f.Family.GetProfilesAsync(Owner)).Single().Credits, Is.EqualTo(1));
        Assert.That(await f.Family.GetUnlockedAlbumsAsync(Owner, p.Id), Has.Count.EqualTo(1));
        Assert.That(await f.Family.GetLedgerAsync(Owner, p.Id), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task AlbumReorderRetainsUniqueMembershipRows()
    {
        var album = await f.AlbumAsync(1, 2, 3);
        await f.Albums.SaveAlbumAsync(Owner, album.Id, "Reordered", null, null, false, 0, [3, 1], album.Revision);
        var current = await f.Albums.GetAlbumAsync(Owner, album.Id);
        Assert.That(current.Tracks.OrderBy(t => t.Position).Select(t => t.MediaLibraryItemId), Is.EqualTo(new[] { 3, 1 }));
    }

    [Test]
    public async Task ConcurrentConfirmationStoresOneDurableJob()
    {
        var album = await f.AlbumAsync(1);
        var preview = await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append);
        var id = Guid.NewGuid();
        var results = await Task.WhenAll(f.Uploads.ConfirmAsync(Owner, preview, id), f.Uploads.ConfirmAsync(Owner, preview, id));
        Assert.That(results[0].Id, Is.EqualTo(results[1].Id));
        Assert.That(await f.Uploads.GetJobsAsync(Owner), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ConcurrentFolderMovesCannotCreateACycle()
    {
        var a = await f.AlbumAsync(1);
        var b = await f.AlbumAsync(2);
        var outcomes = await Task.WhenAll(
            Attempt(async () => { await f.Albums.SaveAlbumAsync(Owner, a.Id, "A", null, b.Id, false, 0, [1], a.Revision); }),
            Attempt(async () => { await f.Albums.SaveAlbumAsync(Owner, b.Id, "B", null, a.Id, false, 0, [2], b.Revision); }));
        Assert.That(outcomes.Count(x => x), Is.EqualTo(1));
        Assert.That((await f.Albums.GetAlbumsAsync(Owner)).Count(x => x.ParentId == null), Is.EqualTo(1));
    }

    [Test]
    public async Task DirectReferencedTrackDeletionRemainsRejected()
    {
        await f.AlbumAsync(1);
        await using var db = await f.Factory.CreateDbContextAsync();
        db.MediaLibraryItems.Remove((await db.MediaLibraryItems.FindAsync(1))!);
        Assert.ThrowsAsync<DbUpdateException>(async () => await db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.That(await db.AlbumTracks.CountAsync(), Is.EqualTo(1));
        Assert.That(await db.MediaLibraryItems.AnyAsync(m => m.Id == 1), Is.True);
    }

    [Test]
    public async Task ParentAccountDeletionRetainsNoFamilyOrAlbumRecords()
    {
        var parent = await f.AlbumAsync(1);
        await f.Albums.SaveAlbumAsync(Owner, null, "Nested", null, parent.Id, false, 0, [2]);
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", "🐻", [1]);
        await f.Family.GrantCreditsAsync(Owner, profile.Id, 5, "Earned");
        await f.Family.CreateVoucherAsync(Owner, 2);
        var preview = await f.Uploads.PreviewAsync(Owner, parent.Id, "home", "tonie", AlbumUploadMode.Append, profile.Id);
        await f.Uploads.ConfirmAsync(Owner, preview, Guid.NewGuid());
        await using var db = await f.Factory.CreateDbContextAsync();
        db.Users.Remove((await db.Users.FindAsync(Owner))!);
        await db.SaveChangesAsync();
        Assert.That(await db.Albums.CountAsync(a => a.UserId == Owner), Is.Zero);
        Assert.That(await db.FamilyProfiles.CountAsync(a => a.UserId == Owner), Is.Zero);
        Assert.That(await db.AlbumUploads.CountAsync(a => a.UserId == Owner), Is.Zero);
    }

    private static async Task<bool> Attempt(Func<Task> action)
    {
        try { await action(); return true; }
        catch (WorkflowException) { return false; }
    }

    private sealed class TwoWriters : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        private int arrivals;
        private TaskCompletionSource signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Reset() { Enabled = false; arrivals = 0; signal = new(TaskCreationOptions.RunContinuationsAsynchronously); }
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Enabled || eventData.Context?.ChangeTracker.Entries<CreditEntry>().Any(e => e.State == EntityState.Added) != true) return result;
            if (Interlocked.Increment(ref arrivals) == 2) signal.TrySetResult();
            await signal.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            return result;
        }
    }
}
