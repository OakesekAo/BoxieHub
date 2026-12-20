using System.Security.Claims;
using BoxieHub.Controllers;
using BoxieHub.Models;
using BoxieHub.Services.Family;
using BoxieHub.Tests.Fixtures;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static BoxieHub.Tests.Fixtures.ParityFixture;

namespace BoxieHub.Tests.Unit.Controllers;

public class ListenerFileAccessTests
{
    [Fact]
    public async Task FilesEnforceIdentityVisibilityUnlockAndCurrentMembership()
    {
        await using var f = new ParityFixture();
        await f.SeedAsync();
        var album = await f.AlbumAsync(1);
        await f.Albums.SetCoverAsync(Owner, album.Id, [137, 80, 78, 71, 13, 10, 26, 10]);
        album = await f.Albums.GetAlbumAsync(Owner, album.Id);
        album = await f.Albums.SaveAlbumAsync(Owner, album.Id, album.Title, null, null, false, 4, [1], album.Revision);
        album = await f.Albums.GetAlbumAsync(Owner, album.Id);
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", FamilyService.Avatars[0], [1]);
        await f.Family.SetShopEnabledAsync(Owner, true);
        await using var db = await f.Factory.CreateDbContextAsync();
        var audio = album.Tracks.Single().MediaLibraryItem.FileUploadId;
        var controller = new UploadsController(db, f.Storage.Object, NullLogger<UploadsController>.Instance)
        { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        void Identity(string? user, int? listener = null) => controller.HttpContext.User = new ClaimsPrincipal(
            new ClaimsIdentity(user == null ? [] : new List<Claim> { new(ClaimTypes.NameIdentifier, user) }
                .Concat(listener.HasValue ? [new Claim(FamilyAuthorization.ProfileClaim, listener.Value.ToString())] : []),
                user == null ? null : "test"));

        Identity(null);
        Assert.IsType<UnauthorizedResult>(await controller.GetImage(audio));
        Identity("other");
        Assert.IsType<NotFoundResult>(await controller.GetImage(audio));
        Identity(Owner, profile.Id);
        Assert.IsType<FileContentResult>(await controller.GetImage(album.CoverId!.Value));
        Assert.IsType<NotFoundResult>(await controller.GetImage(audio));
        await f.Family.GrantCreditsAsync(Owner, profile.Id, 4, "Earned");
        await f.Family.PurchaseAlbumAsync(Owner, profile.Id, album.Id);
        Assert.IsType<FileContentResult>(await controller.GetImage(audio));
        Identity(Owner, profile.Id + 100);
        Assert.IsType<NotFoundResult>(await controller.GetImage(audio));
        Identity(Owner, profile.Id);
        var parent = await f.AlbumAsync();
        await f.Albums.SaveAlbumAsync(Owner, album.Id, album.Title, null, parent.Id, false, 4, [1], album.Revision);
        await f.Albums.SaveAlbumAsync(Owner, parent.Id, parent.Title, null, null, true, 0, [], parent.Revision);
        Assert.IsType<NotFoundResult>(await controller.GetImage(audio));
        Assert.IsType<NotFoundResult>(await controller.GetImage(album.CoverId.Value));
        var custom = new FileUpload { Id = Guid.NewGuid(), Data = [1], ContentType = "image/png" };
        db.FileUploads.Add(custom);
        var character = (await db.Characters.FindAsync(1))!;
        character.CustomImageId = custom.Id;
        await db.SaveChangesAsync();
        Assert.IsType<FileContentResult>(await controller.GetImage(custom.Id));
        db.HouseholdMembers.RemoveRange(db.HouseholdMembers);
        await db.SaveChangesAsync();
        Assert.IsType<NotFoundResult>(await controller.GetImage(custom.Id));
    }
}
