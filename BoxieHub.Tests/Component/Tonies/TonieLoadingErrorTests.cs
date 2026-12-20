using System.Security.Claims;
using Bunit;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Models.BoxieCloud;
using BoxieHub.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using ToniesPage = BoxieHub.Components.Pages.Tonies.Index;

namespace BoxieHub.Tests.Component.Tonies;

public class TonieLoadingErrorTests : TestContext
{
    [Fact]
    public void FailedLoad_ShowsSafeReferenceAndRetryCanRecover()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new ApplicationDbContext(options);
        db.TonieCredentials.Add(new TonieCredential
        {
            UserId = "owner", TonieUsername = "owner@example.invalid",
            EncryptedPassword = "encrypted", DisplayName = "Family", IsDefault = true
        });
        db.SaveChanges();
        var factory = new Mock<IDbContextFactory<ApplicationDbContext>>();
        factory.Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new ApplicationDbContext(options));
        Services.AddSingleton(factory.Object);
        Services.AddSingleton(db);
        Services.AddLogging();
        var auth = new Mock<AuthenticationStateProvider>();
        auth.Setup(x => x.GetAuthenticationStateAsync()).ReturnsAsync(
            new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "owner")], "test"))));
        Services.AddSingleton(auth.Object);
        var service = new Mock<ITonieService>();
        service.Setup(x => x.GetUserCreativeTonieAsync("owner", false, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("private-upstream-secret"));
        service.Setup(x => x.GetUserCreativeTonieAsync("owner", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((new List<CreativeTonieDto>(), false));
        Services.AddSingleton(service.Object);

        var page = RenderComponent<ToniesPage>();
        page.WaitForAssertion(() =>
        {
            Assert.Contains("Support reference:", page.Markup);
            Assert.DoesNotContain("private-upstream-secret", page.Markup);
            Assert.DoesNotContain("Technical Details", page.Markup);
            Assert.DoesNotContain("No Tonies Found", page.Markup);
            Assert.Contains("Family", page.Markup);
        });
        page.Find(".alert-danger button.btn-outline-danger").Click();
        page.WaitForAssertion(() =>
        {
            Assert.Empty(page.FindAll(".alert-danger"));
            Assert.Contains("No Tonies Found", page.Markup);
        });
        service.Verify(x => x.GetUserCreativeTonieAsync("owner", true, It.IsAny<CancellationToken>()), Times.Once);
    }
}
