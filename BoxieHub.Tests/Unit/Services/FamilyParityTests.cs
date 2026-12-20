using BoxieHub.Models;
using BoxieHub.Services;
using BoxieHub.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static BoxieHub.Tests.Fixtures.ParityFixture;

namespace BoxieHub.Tests.Unit.Services;

public class FamilyParityTests : IAsyncLifetime
{
    private readonly ParityFixture f = new();
    public Task InitializeAsync() => f.SeedAsync();
    public async Task DisposeAsync() => await f.DisposeAsync();

    [Fact]
    public async Task ProfilesRequireOwnedToniesAndRemainPrivate()
    {
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", "🦊", [1]);
        Assert.Single((await f.Family.GetProfilesAsync(Owner)).Single().Tonies);
        Assert.Empty(await f.Family.GetProfilesAsync("other"));
        await Assert.ThrowsAsync<WorkflowException>(() => f.Family.SaveProfileAsync("other", null, "Other", "🐻", [1]));
        await Assert.ThrowsAsync<WorkflowException>(() => f.Family.SaveProfileAsync("other", profile.Id, "Other", "🐻", []));
        await Assert.ThrowsAsync<WorkflowException>(() => f.Family.GetLedgerAsync("other", profile.Id));
    }

    [Fact]
    public async Task ChildUploadsEnforceAssignmentsOnTheServer()
    {
        var album = await f.AlbumAsync(1);
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", "🦊", []);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append, profile.Id));
        await f.Family.SaveProfileAsync(Owner, profile.Id, "Sam", "🦊", [1]);
        await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append, profile.Id);
        await f.Albums.SaveAlbumAsync(Owner, album.Id, album.Title, null, null, true, 0, [1], album.Revision);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append, profile.Id));
    }

    [Fact]
    public async Task ShopIsOptionalAndParentUploadsDoNotSpendChildCredits()
    {
        var album = await f.Albums.SaveAlbumAsync(Owner, null, "Paid album", null, null, false, 10, [1]);
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", "🦊", [1]);
        Assert.False(await f.Family.IsShopEnabledAsync(Owner));
        await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append, profile.Id);
        await f.Family.SetShopEnabledAsync(Owner, true);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append, profile.Id));
        await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append);
        Assert.Empty(await f.Family.GetLedgerAsync(Owner, profile.Id));
    }

    [Fact]
    public async Task VoucherCanOnlyBeRedeemedOnceByTheOwningFamily()
    {
        await f.Family.SetShopEnabledAsync(Owner, true);
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", "🦊", [1]);
        var voucher = await f.Family.CreateVoucherAsync(Owner, 5);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Family.RedeemVoucherAsync("other", profile.Id, voucher.Code));
        await f.Family.RedeemVoucherAsync(Owner, profile.Id, voucher.Code.ToLowerInvariant());
        await Assert.ThrowsAsync<WorkflowException>(() => f.Family.RedeemVoucherAsync(Owner, profile.Id, voucher.Code));
        Assert.Equal(5, (await f.Family.GetProfilesAsync(Owner)).Single().Credits);
        var entry = Assert.Single(await f.Family.GetLedgerAsync(Owner, profile.Id));
        Assert.Equal(5, entry.Amount);
        Assert.Equal(5, entry.Balance);
    }

    [Fact]
    public async Task AlbumPurchaseIsAnAuditableOneTimeUnlock()
    {
        await f.Family.SetShopEnabledAsync(Owner, true);
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", "🦊", [1]);
        var album = await f.Albums.SaveAlbumAsync(Owner, null, "Paid album", null, null, false, 3, [1]);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Family.PurchaseAlbumAsync(Owner, profile.Id, album.Id));
        await f.Family.GrantCreditsAsync(Owner, profile.Id, 5, "Helping out");
        await f.Family.PurchaseAlbumAsync(Owner, profile.Id, album.Id);
        await f.Family.PurchaseAlbumAsync(Owner, profile.Id, album.Id);
        Assert.Equal(2, (await f.Family.GetProfilesAsync(Owner)).Single().Credits);
        Assert.Contains(album.Id, await f.Family.GetUnlockedAlbumsAsync(Owner, profile.Id));
        Assert.Equal(new[] { -3, 5 }, (await f.Family.GetLedgerAsync(Owner, profile.Id)).Select(e => e.Amount));
        await f.Uploads.PreviewAsync(Owner, album.Id, "home", "tonie", AlbumUploadMode.Append, profile.Id);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100001)]
    public async Task InvalidAwardsCannotChangeBalance(int amount)
    {
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", "🦊", []);
        await Assert.ThrowsAsync<WorkflowException>(() => f.Family.GrantCreditsAsync(Owner, profile.Id, amount, "Invalid"));
        Assert.Equal(0, (await f.Family.GetProfilesAsync(Owner)).Single().Credits);
        Assert.Empty(await f.Family.GetLedgerAsync(Owner, profile.Id));
    }
}
