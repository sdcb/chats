using System.Text.Json.Nodes;
using Chats.BE.Controllers.Chats.Chats.Dtos;
using Chats.BE.Infrastructure.Functional;
using Chats.BE.Services.CodeInterpreter;
using Chats.BE.Services.FileServices;
using Chats.BE.Services.Models.ChatServices.OpenAI;
using Chats.BE.Services.Models.Neutral;
using Chats.DB;
using Chats.DockerInterface;
using Chats.DockerInterface.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Chats.BE.UnitTest.CodeInterpreter;

public sealed class DeliverFileToolTests
{
    private static ServiceProvider CreateServiceProvider(string dbName)
    {
        ServiceCollection services = new();
        services.AddDbContext<ChatsDB>(o => o.UseInMemoryDatabase(dbName));
        return services.BuildServiceProvider();
    }

    private static CodeInterpreterExecutor CreateExecutor(
        ServiceProvider sp,
        FakeDockerService docker,
        CodeInterpreterOptions? options = null,
        CodePodConfig? codePodConfig = null)
    {
        return new CodeInterpreterExecutor(
            docker,
            fileServiceFactory: null!,
            new FileImageInfoService(NullLogger<FileImageInfoService>.Instance),
            sp.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(codePodConfig ?? new CodePodConfig()),
            Options.Create(options ?? new CodeInterpreterOptions()),
            NullLogger<CodeInterpreterExecutor>.Instance);
    }

    private static async Task<ChatDockerSession> SeedSessionAsync(ServiceProvider sp, string label = "s1", string containerId = "container-123")
    {
        using IServiceScope scope = sp.CreateScope();
        ChatsDB db = scope.ServiceProvider.GetRequiredService<ChatsDB>();

        db.ChatTurns.Add(new ChatTurn
        {
            Id = 1,
            ChatId = 1,
            ParentId = null,
            IsUser = false,
            Chat = null!,
        });

        DateTime now = DateTime.UtcNow;
        ChatDockerSession session = new()
        {
            OwnerTurnId = 1,
            Label = label,
            ContainerId = containerId,
            Image = "mcr.microsoft.com/dotnet/sdk:10.0",
            ShellPrefix = "/bin/sh,-lc",
            NetworkMode = 0,
            CreatedAt = now.AddMinutes(-10),
            LastActiveAt = now.AddMinutes(-5),
            ExpiresAt = now.AddMinutes(30),
        };

        db.ChatDockerSessions.Add(session);
        await db.SaveChangesAsync();
        return session;
    }

    private static CodeInterpreterExecutor.TurnContext CreateContext(ChatDockerSession session)
    {
        return new CodeInterpreterExecutor.TurnContext
        {
            MessageTurns = [new ChatTurn { Id = 1, ChatDockerSessions = [session] }],
            MessageSteps = [],
            CurrentAssistantTurn = new ChatTurn { Id = 1, ChatId = 1, Chat = null! },
            ClientInfoId = 1,
        };
    }

    [Fact]
    public void AddTools_ShouldIncludeDeliverFile_WithSessionAndPathRequired()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(AddTools_ShouldIncludeDeliverFile_WithSessionAndPathRequired));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);

        List<ChatTool> tools = [];
        executor.AddTools(tools);

        FunctionTool deliver = Assert.Single(tools.OfType<FunctionTool>(), x => x.FunctionName == CodeInterpreterExecutor.DeliverFileToolName);
        Assert.Contains("ALWAYS use this tool", deliver.FunctionDescription);

        JsonObject schema = (JsonObject)JsonNode.Parse(deliver.FunctionParameters!)!;
        JsonObject props = (JsonObject)schema["properties"]!;
        HashSet<string> required = schema["required"]!.AsArray()
            .Select(x => x!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("sessionId", props);
        Assert.Contains("path", props);
        Assert.Contains("fileName", props);
        Assert.Contains("sessionId", required);
        Assert.Contains("path", required);
        Assert.DoesNotContain("fileName", required);
    }

    [Fact]
    public void BuildSystemMessage_ShouldUseDeliverFile_InsteadOfArtifactsDirectory()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(BuildSystemMessage_ShouldUseDeliverFile_InsteadOfArtifactsDirectory));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);

        NeutralSystemMessage message = executor.BuildSystemMessage("custom prompt");
        string text = message.Contents.Single().Text;

        Assert.Contains("custom prompt", text);
        Assert.Contains("deliver_file", text);
        Assert.Contains("view_image only to inspect images", text);
        Assert.Contains("do not print sandbox paths", text);
        Assert.Contains("brief one-sentence progress update", text);
        Assert.DoesNotContain("Artifacts directory", text);
        Assert.DoesNotContain("MUST copy", text);
        Assert.Equal(text, executor.BuildSystemMessage("custom prompt").Contents.Single().Text);
    }

    [Fact]
    public async Task DeliverFile_ShouldQueueArtifactAndReturnDetails()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldQueueArtifactAndReturnDetails));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        byte[] bytes = [0x25, 0x50, 0x44, 0x46, 0x2D];
        docker.AddFile(session.ContainerId, "/app/report.pdf", bytes);

        Result<string> result = await executor.DeliverFile(ctx, session.Label, "/app/report.pdf", fileName: null, CancellationToken.None);
        List<CodeInterpreterExecutor.PendingFileArtifact> artifacts = executor.DrainPendingArtifacts(ctx);

        Assert.True(result.IsSuccess);
        Assert.Contains("Delivered to user: report.pdf", result.Value);
        Assert.Contains("5B", result.Value);
        Assert.Contains("application/pdf", result.Value);
        CodeInterpreterExecutor.PendingFileArtifact artifact = Assert.Single(artifacts);
        Assert.Equal("/app/report.pdf", artifact.SourcePath);
        Assert.Equal("report.pdf", artifact.FileName);
        Assert.Equal("application/pdf", artifact.ContentType);
        Assert.Equal(bytes, artifact.Bytes);
        Assert.Empty(executor.DrainPendingArtifacts(ctx));
    }

    [Fact]
    public async Task DeliverFile_ShouldResolveRelativePath_AndApplyFileNameOverride()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldResolveRelativePath_AndApplyFileNameOverride));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker, codePodConfig: new CodePodConfig { WorkDir = "/workspace" });
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        byte[] bytes = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31];
        docker.AddFile(session.ContainerId, "/workspace/out/result.bin", bytes);

        Result<string> result = await executor.DeliverFile(ctx, session.Label, "out/result.bin", fileName: "final report.pdf", CancellationToken.None);
        CodeInterpreterExecutor.PendingFileArtifact artifact = Assert.Single(executor.DrainPendingArtifacts(ctx));

        Assert.True(result.IsSuccess);
        Assert.Contains("Delivered to user: final report.pdf", result.Value);
        Assert.Equal("/workspace/out/result.bin", artifact.SourcePath);
        Assert.Equal("final report.pdf", artifact.FileName);
        Assert.Equal("application/pdf", artifact.ContentType);
        Assert.Equal(bytes, artifact.Bytes);
    }

    [Theory]
    [InlineData("../evil.pdf")]
    [InlineData("dir/evil.pdf")]
    [InlineData("dir\\evil.pdf")]
    public async Task DeliverFile_ShouldRejectFileNameWithPathSeparators(string invalidFileName)
    {
        using ServiceProvider sp = CreateServiceProvider($"{nameof(DeliverFile_ShouldRejectFileNameWithPathSeparators)}_{Guid.NewGuid():N}");
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        docker.AddFile(session.ContainerId, "/app/report.pdf", [0x25, 0x50, 0x44, 0x46]);

        Result<string> result = await executor.DeliverFile(ctx, session.Label, "/app/report.pdf", invalidFileName, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Contains("simple file name", result.Error);
        Assert.Empty(executor.DrainPendingArtifacts(ctx));
    }

    [Fact]
    public async Task DeliverFile_ShouldRejectMissingFile()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldRejectMissingFile));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);

        Result<string> result = await executor.DeliverFile(ctx, session.Label, "/app/missing.pdf", fileName: null, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Contains("Failed to read 'missing.pdf'", result.Error);
        Assert.Empty(executor.DrainPendingArtifacts(ctx));
    }

    [Fact]
    public async Task DeliverFile_ShouldRejectDirectory()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldRejectDirectory));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        docker.AddDirectory(session.ContainerId, "/app/folder");

        Result<string> result = await executor.DeliverFile(ctx, session.Label, "/app/folder", fileName: null, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Contains("is a directory", result.Error);
        Assert.Empty(executor.DrainPendingArtifacts(ctx));
    }

    [Fact]
    public async Task DeliverFile_ShouldRejectEmptyFile()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldRejectEmptyFile));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        docker.AddFile(session.ContainerId, "/app/empty.txt", []);

        Result<string> result = await executor.DeliverFile(ctx, session.Label, "/app/empty.txt", fileName: null, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Contains("is empty", result.Error);
        Assert.Empty(executor.DrainPendingArtifacts(ctx));
    }

    [Fact]
    public async Task DeliverFile_ShouldRejectTooLargeFile()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldRejectTooLargeFile));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker, new CodeInterpreterOptions { MaxSingleUploadBytes = 4 });
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        docker.AddFile(session.ContainerId, "/app/report.pdf", [0x25, 0x50, 0x44, 0x46, 0x2D]);

        Result<string> result = await executor.DeliverFile(ctx, session.Label, "/app/report.pdf", fileName: null, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Contains("too large to deliver", result.Error);
        Assert.Empty(executor.DrainPendingArtifacts(ctx));
    }

    [Fact]
    public async Task DeliverFile_ShouldEnforceTotalBytesPerTurn()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldEnforceTotalBytesPerTurn));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker, new CodeInterpreterOptions { MaxTotalUploadBytesPerTurn = 6 });
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        docker.AddFile(session.ContainerId, "/app/a.txt", "1234"u8.ToArray());
        docker.AddFile(session.ContainerId, "/app/b.txt", "5678"u8.ToArray());

        Result<string> first = await executor.DeliverFile(ctx, session.Label, "/app/a.txt", fileName: null, CancellationToken.None);
        Result<string> second = await executor.DeliverFile(ctx, session.Label, "/app/b.txt", fileName: null, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Single(executor.DrainPendingArtifacts(ctx));
        Assert.True(second.IsFailure);
        Assert.Contains("File delivery limit", second.Error);
        Assert.Contains("8B > 6B", second.Error);
    }

    [Fact]
    public async Task DeliverFile_ShouldEnforceFileCountPerTurn()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldEnforceFileCountPerTurn));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker, new CodeInterpreterOptions { MaxArtifactsFilesToUpload = 1 });
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        docker.AddFile(session.ContainerId, "/app/a.txt", "a"u8.ToArray());
        docker.AddFile(session.ContainerId, "/app/b.txt", "b"u8.ToArray());

        Result<string> first = await executor.DeliverFile(ctx, session.Label, "/app/a.txt", fileName: null, CancellationToken.None);
        Result<string> second = await executor.DeliverFile(ctx, session.Label, "/app/b.txt", fileName: null, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Single(executor.DrainPendingArtifacts(ctx));
        Assert.True(second.IsFailure);
        Assert.Contains("max 1 files", second.Error);
    }

    [Fact]
    public async Task DeliverFile_ShouldDeduplicateSameContentWithinTurn_AndAllowChangedContent()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldDeduplicateSameContentWithinTurn_AndAllowChangedContent));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        byte[] firstBytes = "v1"u8.ToArray();
        docker.AddFile(session.ContainerId, "/app/report.txt", firstBytes);

        Result<string> first = await executor.DeliverFile(ctx, session.Label, "/app/report.txt", fileName: null, CancellationToken.None);
        Assert.True(first.IsSuccess);
        Assert.Single(executor.DrainPendingArtifacts(ctx));

        Result<string> duplicate = await executor.DeliverFile(ctx, session.Label, "/app/report.txt", fileName: null, CancellationToken.None);
        Assert.True(duplicate.IsSuccess);
        Assert.Contains("Already delivered in this turn", duplicate.Value);
        Assert.Empty(executor.DrainPendingArtifacts(ctx));

        byte[] secondBytes = "v2-updated"u8.ToArray();
        docker.AddFile(session.ContainerId, "/app/report.txt", secondBytes);
        Result<string> updated = await executor.DeliverFile(ctx, session.Label, "/app/report.txt", fileName: null, CancellationToken.None);
        Assert.True(updated.IsSuccess);
        Assert.Contains("Delivered to user:", updated.Value);
        CodeInterpreterExecutor.PendingFileArtifact artifact = Assert.Single(executor.DrainPendingArtifacts(ctx));
        Assert.Equal(secondBytes, artifact.Bytes);
    }

    [Fact]
    public async Task DeliverFile_ShouldDeliverAgain_AfterViewImageAttachedSameFile()
    {
        using ServiceProvider sp = CreateServiceProvider(nameof(DeliverFile_ShouldDeliverAgain_AfterViewImageAttachedSameFile));
        FakeDockerService docker = new();
        CodeInterpreterExecutor executor = CreateExecutor(sp, docker);
        ChatDockerSession session = await SeedSessionAsync(sp);
        CodeInterpreterExecutor.TurnContext ctx = CreateContext(session);
        byte[] pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        docker.AddFile(session.ContainerId, "/app/chart.png", pngBytes);

        Result<string> viewResult = await executor.ViewImage(ctx, session.Label, "/app/chart.png", CancellationToken.None);
        Assert.True(viewResult.IsSuccess);
        CodeInterpreterExecutor.PendingFileArtifact viewArtifact = Assert.Single(executor.DrainPendingArtifacts(ctx));
        Assert.Equal("chart.png", viewArtifact.FileName);

        Result<string> deliverResult = await executor.DeliverFile(ctx, session.Label, "/app/chart.png", fileName: "最终图表.png", CancellationToken.None);
        Assert.True(deliverResult.IsSuccess);
        Assert.Contains("Delivered to user: 最终图表.png", deliverResult.Value);
        CodeInterpreterExecutor.PendingFileArtifact deliveredArtifact = Assert.Single(executor.DrainPendingArtifacts(ctx));
        Assert.Equal("/app/chart.png", deliveredArtifact.SourcePath);
        Assert.Equal("最终图表.png", deliveredArtifact.FileName);
        Assert.Equal("image/png", deliveredArtifact.ContentType);
        Assert.Equal(pngBytes, deliveredArtifact.Bytes);

        Result<string> duplicate = await executor.DeliverFile(ctx, session.Label, "/app/chart.png", fileName: "最终图表.png", CancellationToken.None);
        Assert.True(duplicate.IsSuccess);
        Assert.Contains("Already delivered in this turn", duplicate.Value);
        Assert.Empty(executor.DrainPendingArtifacts(ctx));
    }
}
