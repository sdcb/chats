using Chats.BE.Infrastructure.Functional;
using Chats.BE.Services.CodeInterpreter;
using Chats.BE.Services.FileServices;
using Chats.BE.Services.UrlEncryption;
using Chats.DB;
using Chats.DB.Enums;
using Chats.DockerInterface;
using Chats.DockerInterface.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using DBFile = Chats.DB.File;

namespace Chats.BE.UnitTest.CodeInterpreter;

public sealed class DownloadChatFilesToolTests
{
    private sealed class FakeFileServiceFactory(IReadOnlyDictionary<string, byte[]> blobs) : IFileServiceFactory
    {
        public IFileService Create(FileService dbfs) => new InMemoryFileService(blobs);
    }

    private sealed class InMemoryFileService(IReadOnlyDictionary<string, byte[]> blobs) : IFileService
    {
        public Task<string> Upload(FileUploadRequest request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<Stream> Download(string storageKey, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!blobs.TryGetValue(storageKey, out byte[]? bytes))
            {
                throw new FileNotFoundException($"Missing storageKey: {storageKey}");
            }
            return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        }

        public string CreateDownloadUrl(CreateDownloadUrlRequest request)
            => throw new NotImplementedException();

        public Task<bool> Delete(string storageKey, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    private sealed class ThrowingUrlEncryptionService : IUrlEncryptionService
    {
        public int DecryptAsInt32(string encrypted, EncryptionPurpose purpose) => throw new NotImplementedException();
        public long DecryptAsInt64(string encrypted, EncryptionPurpose purpose) => throw new NotImplementedException();
        public string Encrypt(int id, EncryptionPurpose purpose) => throw new NotImplementedException();
        public string Encrypt(long id, EncryptionPurpose purpose) => throw new NotImplementedException();
        public string CreateSignedPath(TimedId timedId, EncryptionPurpose purpose) => throw new NotImplementedException();
        public Result<int> DecodeSignedPathAsInt32(string path, long validBefore, string hash, EncryptionPurpose purpose) => throw new NotImplementedException();
    }

    private static ServiceProvider CreateServiceProvider(string dbName)
    {
        ServiceCollection services = new();
        services.AddDbContext<ChatsDB>(o => o.UseInMemoryDatabase(dbName));
        return services.BuildServiceProvider();
    }

    private static CodeInterpreterExecutor CreateExecutor(ServiceProvider sp, FakeDockerService docker, IReadOnlyDictionary<string, byte[]> blobs, CodePodConfig? codePodConfig = null)
    {
        IFileServiceFactory fsf = new FakeFileServiceFactory(blobs);

        return new CodeInterpreterExecutor(
            docker,
            fsf,
            new FileImageInfoService(NullLogger<FileImageInfoService>.Instance),
            sp.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(codePodConfig ?? new CodePodConfig()),
            Options.Create(new CodeInterpreterOptions()),
            NullLogger<CodeInterpreterExecutor>.Instance);
    }

    private static CodeInterpreterExecutor.TurnContext CreateCtx(ChatDockerSession session, Step[] steps)
    {
        ChatTurn assistantTurn = new() { Id = 123, ChatId = 1, Chat = null! };
        CodeInterpreterExecutor.TurnContext ctx = new()
        {
            MessageTurns = Array.Empty<ChatTurn>(),
            MessageSteps = steps,
            CurrentAssistantTurn = assistantTurn,
            ClientInfoId = 1,
        };

        ctx.SessionsBySessionId[session.Label] = new CodeInterpreterExecutor.TurnContext.SessionState
        {
            DbSession = session,
            ShellPrefix = ["/bin/sh", "-lc"],
            UsedInThisTurn = false,
        };

        return ctx;
    }

    private static FileService CreateLocalFileService()
    {
        return new FileService
        {
            Id = 1,
            FileServiceTypeId = (byte)DBFileServiceType.Local,
            Name = "local",
            Configs = "in-memory",
            IsDefault = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
    }

    private static DBFile CreateDbFile(int id, string fileName, string storageKey, byte[] bytes, FileService localFs)
    {
        return new DBFile
        {
            Id = id,
            FileName = fileName,
            StorageKey = storageKey,
            Size = bytes.Length,
            MediaType = "application/octet-stream",
            FileServiceId = localFs.Id,
            FileService = localFs,
            ClientInfoId = 1,
            CreateUserId = 1,
            CreatedAt = DateTime.UtcNow,
            ClientInfo = null!,
            CreateUser = null!,
        };
    }

    private static Step CreateFileStep(params DBFile[] files)
    {
        return new Step
        {
            TurnId = 1,
            ChatRoleId = (byte)DBChatRole.User,
            CreatedAt = DateTime.UtcNow,
            Turn = new ChatTurn { Id = 1, ChatId = 1, Chat = null! },
            StepContents = [.. files.Select(x => StepContent.FromFile(x))],
        };
    }

    private static async Task<ChatDockerSession> CreateSessionAsync(ServiceProvider sp)
    {
        DateTime now = DateTime.UtcNow;
        ChatDockerSession session = new()
        {
            Id = 1,
            Label = "s1",
            ContainerId = "container-1",
            Image = "mcr.microsoft.com/dotnet/sdk:10.0",
            ShellPrefix = "/bin/sh,-lc",
            NetworkMode = (byte)NetworkMode.None,
            CreatedAt = now,
            LastActiveAt = now,
            ExpiresAt = now.AddMinutes(10),
        };

        using IServiceScope scope = sp.CreateScope();
        ChatsDB db = scope.ServiceProvider.GetRequiredService<ChatsDB>();
        db.ChatDockerSessions.Add(session);
        await db.SaveChangesAsync();
        return session;
    }

    [Fact]
    public async Task DownloadChatFiles_ShouldOnlyListAndUploadMatchedFiles()
    {
        string dbName = Guid.NewGuid().ToString();
        using ServiceProvider sp = CreateServiceProvider(dbName);

        FileService localFs = CreateLocalFileService();
        byte[] zipBytes = [0x50, 0x4B, 0x03, 0x04, 0x00];
        byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D];

        Dictionary<string, byte[]> blobs = new(StringComparer.Ordinal)
        {
            ["maze_game.zip"] = zipBytes,
            ["maze.png"] = pngBytes,
        };

        DBFile zip = CreateDbFile(1, "maze_game.zip", "maze_game.zip", zipBytes, localFs);
        DBFile png = CreateDbFile(2, "maze.png", "maze.png", pngBytes, localFs);
        Step step = CreateFileStep(png, zip);

        ChatDockerSession session = await CreateSessionAsync(sp);
        FakeDockerService docker = new();
        CodeInterpreterExecutor exec = CreateExecutor(sp, docker, blobs, new CodePodConfig { WorkDir = "/workspace" });
        CodeInterpreterExecutor.TurnContext ctx = CreateCtx(session, [step]);

        Result<string> done = await exec.DownloadChatFiles(
            ctx,
            session.Label,
            ["maze_game.zip"],
            overwrite: false,
            cancellationToken: CancellationToken.None);

        Assert.True(done.IsSuccess);
        Assert.Contains("maze_game.zip", done.Value);
        Assert.Contains("type: application/octet-stream", done.Value);
        Assert.DoesNotContain("maze.png", done.Value);

        Assert.Single(docker.Uploads);
        Assert.Equal("container-1", docker.Uploads[0].ContainerId);
        Assert.Equal("/workspace/maze_game.zip", docker.Uploads[0].Path);
        Assert.Equal(zipBytes, docker.Uploads[0].Content);
    }

    [Fact]
    public async Task DownloadChatFiles_ShouldSkipExistingFile_UnlessOverwriteIsTrue()
    {
        string dbName = Guid.NewGuid().ToString();
        using ServiceProvider sp = CreateServiceProvider(dbName);

        FileService localFs = CreateLocalFileService();
        byte[] zipBytes = [0x50, 0x4B, 0x03, 0x04, 0x00];
        byte[] existingBytes = [0x01, 0x02, 0x03];
        Dictionary<string, byte[]> blobs = new(StringComparer.Ordinal)
        {
            ["maze_game.zip"] = zipBytes,
        };
        DBFile zip = CreateDbFile(1, "maze_game.zip", "maze_game.zip", zipBytes, localFs);
        Step step = CreateFileStep(zip);

        ChatDockerSession session = await CreateSessionAsync(sp);
        FakeDockerService docker = new();
        docker.AddFile(session.ContainerId, "/workspace/maze_game.zip", existingBytes);
        CodeInterpreterExecutor exec = CreateExecutor(sp, docker, blobs, new CodePodConfig { WorkDir = "/workspace" });
        CodeInterpreterExecutor.TurnContext ctx = CreateCtx(session, [step]);

        Result<string> skipped = await exec.DownloadChatFiles(
            ctx,
            session.Label,
            ["maze_game.zip"],
            overwrite: false,
            cancellationToken: CancellationToken.None);

        Assert.True(skipped.IsSuccess);
        Assert.Contains("Already present (skipped; pass overwrite=true to replace):", skipped.Value);
        Assert.Contains("maze_game.zip", skipped.Value);
        Assert.Empty(docker.Uploads);

        Result<string> overwritten = await exec.DownloadChatFiles(
            ctx,
            session.Label,
            ["maze_game.zip"],
            overwrite: true,
            cancellationToken: CancellationToken.None);

        Assert.True(overwritten.IsSuccess);
        Assert.Contains("Downloaded:", overwritten.Value);
        Assert.DoesNotContain("Already present", overwritten.Value);
        Assert.Single(docker.Uploads);
        Assert.Equal(zipBytes, docker.Uploads[0].Content);
    }

    [Fact]
    public async Task DownloadChatFiles_ShouldReportDownloadedAndSkippedTogether()
    {
        string dbName = Guid.NewGuid().ToString();
        using ServiceProvider sp = CreateServiceProvider(dbName);

        FileService localFs = CreateLocalFileService();
        byte[] aBytes = "new-a"u8.ToArray();
        byte[] bBytes = "new-b"u8.ToArray();
        Dictionary<string, byte[]> blobs = new(StringComparer.Ordinal)
        {
            ["a.txt"] = aBytes,
            ["b.txt"] = bBytes,
        };
        DBFile a = CreateDbFile(1, "a.txt", "a.txt", aBytes, localFs);
        DBFile b = CreateDbFile(2, "b.txt", "b.txt", bBytes, localFs);
        Step step = CreateFileStep(a, b);

        ChatDockerSession session = await CreateSessionAsync(sp);
        FakeDockerService docker = new();
        docker.AddFile(session.ContainerId, "/workspace/a.txt", "old-a"u8.ToArray());
        CodeInterpreterExecutor exec = CreateExecutor(sp, docker, blobs, new CodePodConfig { WorkDir = "/workspace" });
        CodeInterpreterExecutor.TurnContext ctx = CreateCtx(session, [step]);

        Result<string> result = await exec.DownloadChatFiles(
            ctx,
            session.Label,
            ["*.txt"],
            overwrite: false,
            cancellationToken: CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Contains("Downloaded:", result.Value);
        Assert.Contains("b.txt", result.Value);
        Assert.Contains("Already present (skipped; pass overwrite=true to replace):", result.Value);
        Assert.Contains("a.txt", result.Value);
        Assert.Single(docker.Uploads);
        Assert.Equal("/workspace/b.txt", docker.Uploads[0].Path);
        Assert.Equal(bBytes, docker.Uploads[0].Content);
    }
}
