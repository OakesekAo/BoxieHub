using System.Security.Claims;
using Bunit;
using BoxieHub.Components.Pages.Albums;
using BoxieHub.Models;
using BoxieHub.Models.BoxieCloud;
using BoxieHub.Services.Family;
using BoxieHub.Tests.Fixtures;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using static BoxieHub.Tests.Fixtures.ParityFixture;
using AlbumUploadPage = BoxieHub.Components.Pages.Albums.Upload;
using ListenerPage = BoxieHub.Components.Pages.Family.Listen;

namespace BoxieHub.Tests.Component.Albums;

public class AlbumWorkflowTests : TestContext
{
    private async Task<ParityFixture> SetupAsync(int? listener = null)
    {
        var f = new ParityFixture();
        await f.SeedAsync();
        Services.AddLogging();
        Services.AddSingleton(f.Albums);
        Services.AddSingleton(f.Uploads);
        Services.AddSingleton(f.Family);
        Services.AddSingleton(f.Tonies.Object);
        f.Tonies.Setup(t => t.GetUserCreativeTonieAsync(Owner, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((new List<CreativeTonieDto> { f.Current }, false));
        var auth = new Mock<AuthenticationStateProvider>();
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, Owner) };
        if (listener.HasValue) claims.Add(new(FamilyAuthorization.ProfileClaim, listener.Value.ToString()));
        auth.Setup(a => a.GetAuthenticationStateAsync()).ReturnsAsync(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(claims, "test"))));
        Services.AddSingleton(auth.Object);
        return f;
    }

    [Fact]
    public async Task ReplacementRequiresVisualReviewAndExplicitAcknowledgement()
    {
        await using var f = await SetupAsync();
        var album = await f.AlbumAsync(2, 1);
        var page = RenderComponent<AlbumUploadPage>(p => p.Add(x => x.Id, album.Id));
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".tonie-picker button")));
        Assert.True(page.Find("button.btn-lg").HasAttribute("disabled"));
        page.Find(".tonie-picker button").Click();
        page.Find("label.upload-choice:last-of-type input").Change(true);
        page.Find("button.btn-lg").Click();
        page.WaitForAssertion(() =>
        {
            Assert.Contains("One last look", page.Markup);
            Assert.Contains("Existing story", page.Markup);
            Assert.True(page.Find("button.btn-lg").HasAttribute("disabled"));
            Assert.Equal(new[] { "Track 2", "Track 1" }, page.FindAll(".track-list li div").Select(x => x.FirstChild!.TextContent));
        });
        Assert.Empty(await f.Uploads.GetJobsAsync(Owner));
        page.Find("input[type=checkbox]").Change(true);
        page.Find("button.btn-lg").Click();
        page.WaitForAssertion(() => Assert.Single(f.Uploads.GetJobsAsync(Owner).GetAwaiter().GetResult()));
        Assert.Equal(AlbumUploadMode.Replace, (await f.Uploads.GetJobsAsync(Owner)).Single().Mode);
    }

    [Fact]
    public async Task NavigatingFromAnExistingAlbumToNewClearsThePreviousDraft()
    {
        await using var f = await SetupAsync();
        var library = new Mock<BoxieHub.Services.IMediaLibraryService>();
        await using var db = await f.Factory.CreateDbContextAsync();
        library.Setup(l => l.GetUserLibraryAsync(Owner, It.IsAny<CancellationToken>()))
            .ReturnsAsync(await db.MediaLibraryItems.Where(m => m.UserId == Owner).ToListAsync());
        Services.AddSingleton(library.Object);
        var album = await f.AlbumAsync(1);
        var page = RenderComponent<Edit>(p => p.Add(x => x.Id, album.Id));
        page.WaitForAssertion(() => Assert.NotEmpty(page.Find("#album-title").GetAttribute("value") ?? ""));
        page.SetParametersAndRender(p => p.Add(x => x.Id, (int?)null));
        page.WaitForAssertion(() =>
        {
            Assert.Equal("", page.Find("#album-title").GetAttribute("value") ?? "");
            Assert.Empty(page.FindAll(".track-list li"));
            Assert.DoesNotContain("Delete album", page.Markup);
        });
    }

    [Fact]
    public async Task SignedListenerCannotDropProfileRestrictionsByOpeningParentUploadUrl()
    {
        await using var f = await SetupAsync(listener: 1);
        var profile = await f.Family.SaveProfileAsync(Owner, null, "Sam", "🦊", []);
        Assert.Equal(1, profile.Id);
        var album = await f.AlbumAsync(1);
        var page = RenderComponent<AlbumUploadPage>(p => p.Add(x => x.Id, album.Id));
        page.WaitForAssertion(() => Assert.Contains("No Tonies available", page.Markup));
        Assert.Empty(page.FindAll(".tonie-picker button"));
    }

    [Fact]
    public async Task SignedListenerCannotReadAnotherProfile()
    {
        await using var f = await SetupAsync(listener: 1);
        await f.Family.SaveProfileAsync(Owner, null, "Sam", "🦊", []);
        var other = await f.Family.SaveProfileAsync(Owner, null, "Private sibling", "🐻", []);
        var page = RenderComponent<ListenerPage>(p => p.Add(x => x.Id, other.Id));
        page.WaitForAssertion(() => Assert.Contains("does not have access", page.Markup));
        Assert.DoesNotContain("Private sibling", page.Markup);
    }
}
