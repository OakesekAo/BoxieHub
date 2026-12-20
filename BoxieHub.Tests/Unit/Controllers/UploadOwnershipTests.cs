using System.Security.Claims;
using BoxieHub.Controllers;
using BoxieHub.Data;
using BoxieHub.Models;
using BoxieHub.Services.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;

namespace BoxieHub.Tests.Unit.Controllers;

public class UploadOwnershipTests
{
    [TestCase(null, typeof(UnauthorizedResult))]
    [TestCase("other-user", typeof(NotFoundResult))]
    [TestCase("owner", typeof(FileContentResult))]
    public async Task PrivateUploadRequiresItsOwner(string? user, Type resultType)
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var id = Guid.NewGuid();
        db.FileUploads.Add(new FileUpload { Id = id, Data = [1, 2], ContentType = "audio/mpeg" });
        db.MediaLibraryItems.Add(new MediaLibraryItem { UserId = "owner", FileUploadId = id, Title = "Private audio" });
        await db.SaveChangesAsync();
        var controller = new UploadsController(db, Mock.Of<IFileStorageService>(), Mock.Of<ILogger<UploadsController>>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        if (user is not null)
            controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, user)], "test"));
        var result = await controller.GetImage(id);
        NUnit.Framework.Assert.That(result, Is.TypeOf(resultType));
    }
}
