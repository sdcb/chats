using Chats.BE.Controllers.Chats.Files;
using Chats.BE.Services;
using Chats.BE.Services.FileServices;
using Chats.BE.Services.UrlEncryption;
using Chats.DB;
using Chats.DB.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text;
using DBFile = Chats.DB.File;

namespace Chats.BE.UnitTest.Controllers.Chats;

public sealed class FileControllerSecurityTests
{
    [Theory]
    [InlineData("text/html", "application/octet-stream")]
    [InlineData("application/xhtml+xml", "application/octet-stream")]
    [InlineData("image/svg+xml", "application/octet-stream")]
    [InlineData("application/javascript", "application/octet-stream")]
    [InlineData("text/plain", "text/plain")]
    [InlineData("image/png", "image/png")]
    [InlineData("image/jpeg", "image/jpeg")]
    [InlineData("image/avif", "image/avif")]
    [InlineData("audio/mpeg", "audio/mpeg")]
    [InlineData("video/mp4", "video/mp4")]
    [InlineData("application/pdf", "application/pdf")]
    [InlineData("not a mime type", "application/octet-stream")]
    [InlineData(null, "application/octet-stream")]
    public void NormalizeUploadMediaType_UsesSafeAllowList(string? declared, string expected)
    {
        Assert.Equal(expected, FileContentSecurity.NormalizeUploadMediaType(declared, Encoding.UTF8.GetBytes("hello")));
    }

    [Fact]
    public void NormalizeUploadMediaType_DetectsRasterImagesFromMagicBytes()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
        byte[] gif = Encoding.ASCII.GetBytes("GIF89a123");
        byte[] webp = [.. Encoding.ASCII.GetBytes("RIFF"), 0, 0, 0, 0, .. Encoding.ASCII.GetBytes("WEBP")];
        byte[] pdf = Encoding.ASCII.GetBytes("%PDF-1.7");

        Assert.Equal("image/png", FileContentSecurity.NormalizeUploadMediaType("text/html", png));
        Assert.Equal("image/jpeg", FileContentSecurity.NormalizeUploadMediaType("text/html", jpeg));
        Assert.Equal("image/gif", FileContentSecurity.NormalizeUploadMediaType("text/html", gif));
        Assert.Equal("image/webp", FileContentSecurity.NormalizeUploadMediaType("text/html", webp));
        Assert.Equal("application/pdf", FileContentSecurity.NormalizeUploadMediaType("text/html", pdf));
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("application/xhtml+xml")]
    [InlineData("image/svg+xml")]
    [InlineData("application/xml")]
    [InlineData("application/javascript")]
    [InlineData("application/octet-stream")]
    [InlineData(null)]
    public void ResolveDeliveryPolicy_ServesUnsafeTypesAsAttachmentOctetStream(string? stored)
    {
        FileDeliveryPolicy policy = FileContentSecurity.ResolveDeliveryPolicy(stored);

        Assert.False(policy.Inline);
        Assert.Equal("application/octet-stream", policy.ContentType);
    }

    [Theory]
    [InlineData("image/png", "image/png")]
    [InlineData("IMAGE/JPEG", "image/jpeg")]
    [InlineData("text/plain", "text/plain")]
    [InlineData("image/gif", "image/gif")]
    [InlineData("image/webp", "image/webp")]
    public void ResolveDeliveryPolicy_AllowsSafeInlineTypes(string stored, string expectedContentType)
    {
        FileDeliveryPolicy policy = FileContentSecurity.ResolveDeliveryPolicy(stored);

        Assert.True(policy.Inline);
        Assert.Equal(expectedContentType, policy.ContentType);
    }

    [Theory]
    [InlineData("text/html", "xss.html", false, "application/octet-stream")]
    [InlineData("image/svg+xml", "xss.svg", false, "application/octet-stream")]
    [InlineData("image/png", "photo.png", true, "image/png")]
    [InlineData("text/plain", "note.txt", true, "text/plain")]
    public async Task ServeStaticFile_SetsSafeHeadersAndDisposition(string storedMediaType, string fileName, bool expectInline, string expectedContentType)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "chats-file-security-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            await System.IO.File.WriteAllTextAsync(Path.Combine(tempDir, fileName), "test content");

            DefaultHttpContext httpContext = new();
            HostUrlService hostUrl = new(new HttpContextAccessor { HttpContext = httpContext });
            FileServiceFactory fileServiceFactory = new(hostUrl, new NoOpUrlEncryptionService());
            using ChatsDB db = new(new DbContextOptionsBuilder<ChatsDB>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options);
            FileController controller = new(db, fileServiceFactory, new NoOpUrlEncryptionService(), NullLogger<FileController>.Instance)
            {
                ControllerContext = new ControllerContext { HttpContext = httpContext }
            };
            DBFile file = new()
            {
                Id = 1,
                FileName = fileName,
                MediaType = storedMediaType,
                StorageKey = fileName,
                FileService = new FileService
                {
                    Id = 1,
                    FileServiceTypeId = (byte)DBFileServiceType.Local,
                    Configs = tempDir,
                },
            };

            IActionResult result = controller.ServeStaticFile(file);

            PhysicalFileResult physical = Assert.IsType<PhysicalFileResult>(result);
            Assert.Equal(expectedContentType, physical.ContentType);

            string contentDisposition = httpContext.Response.Headers[Microsoft.Net.Http.Headers.HeaderNames.ContentDisposition].ToString();
            Assert.StartsWith(expectInline ? "inline;" : "attachment;", contentDisposition);
            Assert.Equal("nosniff", httpContext.Response.Headers[FileContentSecurity.NoSniffHeaderName].ToString());
            Assert.Equal(FileContentSecurity.ContentSecurityPolicyHeaderValue, httpContext.Response.Headers[FileContentSecurity.ContentSecurityPolicyHeaderName].ToString());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
