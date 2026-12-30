using System.Security.Claims;
using System.Text.Json;
using Chats.BE.Controllers.Admin.AdminModels;
using Chats.BE.Controllers.Chats.Models;
using Chats.BE.Controllers.Chats.Models.Dtos;
using Chats.BE.Infrastructure;
using Chats.BE.Services.Sessions;
using Chats.BE.Services.UrlEncryption;
using Chats.DB;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Chats.BE.UnitTest.Controllers.Chats;

public sealed class ModelsControllerTests
{
    [Theory]
    [InlineData("-")]
    [InlineData("admin")]
    public async Task ModelListOnlyReturnsClientFieldsAndRevalidatesCache(string role)
    {
        await using ChatsDB db = await SeedAsync();
        (ModelsController controller, CurrentUser user) = CreateController(1, role);
        controller.Request.Headers.IfNoneMatch = "\"models-list:old\"";
        var result = await controller.Get(db, user, CancellationToken.None);
        ModelDto model = Assert.Single(result.Value!);
        Assert.Equal("test-model", model.Name);
        Assert.Equal(1234, model.ContextWindow);
        Assert.Equal(2m, model.InputFreshTokenPrice1M);
        Assert.True(model.SupportsWebSockets);

        JsonElement json = JsonSerializer.SerializeToElement<object>(model);
        Assert.False(json.TryGetProperty("overrideUrl", out _));
        Assert.False(json.TryGetProperty("customHeaders", out _));
        Assert.False(json.TryGetProperty("customBody", out _));
        Assert.DoesNotContain("admin-only", json.GetRawText());

        string etag = controller.Response.Headers.ETag.ToString();
        Assert.StartsWith("\"models-list-v2:", etag);
        controller.Request.Headers.IfNoneMatch = etag;
        var cached = await controller.Get(db, user, CancellationToken.None);
        Assert.Equal(304, Assert.IsType<StatusCodeResult>(cached.Result).StatusCode);
    }

    [Fact]
    public async Task UnassignedUserGetsEmptyList()
    {
        await using ChatsDB db = await SeedAsync();
        var (controller, user) = CreateController(2, "-");
        var result = await controller.Get(db, user, CancellationToken.None);
        Assert.Empty(result.Value!);
    }

    [Fact]
    public async Task AdminEndpointRetainsUpstreamConfiguration()
    {
        await using ChatsDB db = await SeedAsync();
        var result = await new AdminModelsController(db).GetAdminModels(false, CancellationToken.None);
        var model = Assert.Single(result.Value!);
        JsonElement json = JsonSerializer.SerializeToElement(model);
        Assert.Equal("test-model", json.GetProperty("name").GetString());
        Assert.Equal("https://admin-only.example", json.GetProperty("overrideUrl").GetString());
        Assert.Equal(Headers, json.GetProperty("customHeaders").GetString());
        Assert.Equal(Body, json.GetProperty("customBody").GetString());
    }

    private const string Headers = """{"X-Test":"admin-only"}""";
    private const string Body = """{"setting":"admin-only"}""";

    private static async Task<ChatsDB> SeedAsync()
    {
        ChatsDB db = new(new DbContextOptionsBuilder<ChatsDB>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        ModelKey key = new()
        {
            Id = 1,
            CurrentSnapshot = new ModelKeySnapshot { Id = 1, Name = "key", ModelProviderId = 1 }
        };
        db.UserModels.Add(new UserModel
        {
            UserId = 1,
            Model = new Model
            {
                Id = 1,
                Enabled = true,
                CurrentSnapshot = new ModelSnapshot
                {
                    Id = 1,
                    ModelKeyId = key.Id,
                    ModelKeySnapshot = key.CurrentSnapshot,
                    Name = "test-model",
                    DeploymentName = "deployment",
                    ContextWindow = 1234,
                    InputFreshTokenPrice1M = 2m,
                    SupportsWebSockets = true,
                    OverrideUrl = "https://admin-only.example",
                    CustomHeaders = Headers,
                    CustomBody = Body
                }
            }
        });
        db.ModelKeys.Add(key);
        await db.SaveChangesAsync();
        return db;
    }

    private static (ModelsController, CurrentUser) CreateController(int id, string role)
    {
        NoOpUrlEncryptionService encryption = new();
        DefaultHttpContext context = new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(JwtPropertyKeys.UserId, encryption.EncryptUserId(id)),
                new Claim(JwtPropertyKeys.UserName, $"user{id}"),
                new Claim(JwtPropertyKeys.Role, role)
            ]))
        };
        return (new ModelsController { ControllerContext = new ControllerContext { HttpContext = context } },
            new CurrentUser(new HttpContextAccessor { HttpContext = context }, encryption));
    }
}
