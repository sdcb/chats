using Chats.BE.Services.CodeInterpreter;
using Chats.BE.Services.UserContext;
using Chats.DockerInterface.Models;
using Chats.DB;
using Chats.DB.Enums;
using DBFile = Chats.DB.File;

namespace Chats.BE.UnitTest.CodeInterpreter;

public sealed class CodeInterpreterContextPrefixTests
{
    private static DBFile CreateFile(
        int id,
        string fileName,
        long size,
        string mediaType = "text/plain",
        int? width = null,
        int? height = null)
    {
        DBFile file = new()
        {
            Id = id,
            FileName = fileName,
            StorageKey = $"key-{id}",
            Size = (int)size,
            MediaType = mediaType,
            FileServiceId = 1,
            FileService = null!,
            ClientInfoId = 1,
            CreateUserId = 1,
            CreatedAt = DateTime.UtcNow,
            ClientInfo = null!,
            CreateUser = null!,
        };
        if (width != null && height != null)
        {
            file.FileImageInfo = new FileImageInfo
            {
                FileId = id,
                Width = width.Value,
                Height = height.Value,
            };
        }
        return file;
    }

    private static Step CreateFileStep(DBChatRole role, params DBFile[] files)
    {
        return new Step
        {
            ChatRoleId = (byte)role,
            CreatedAt = DateTime.UtcNow,
            StepContents = [.. files.Select(x => StepContent.FromFile(x))],
        };
    }

    private static ChatDockerSession CreateSession(
        long id,
        string label,
        string image,
        DateTime now,
        DateTime? expiresAt = null,
        DateTime? terminatedAt = null)
    {
        return new ChatDockerSession
        {
            Id = id,
            Label = label,
            ContainerId = $"container-{id}",
            Image = image,
            ShellPrefix = "/bin/sh,-lc",
            NetworkMode = (byte)NetworkMode.None,
            CreatedAt = now,
            LastActiveAt = now,
            ExpiresAt = expiresAt ?? now.AddMinutes(10),
            TerminatedAt = terminatedAt,
        };
    }

    [Fact]
    public void BuildCodeInterpreterContextPrefix_NoFilesNoSessions_ShouldReturnNull()
    {
        string? prefix = CodeInterpreterExecutor.BuildCodeInterpreterContextPrefix(
            messageTurns: [],
            utcNow: DateTime.UtcNow);

        Assert.Null(prefix);
    }

    [Fact]
    public void BuildCodeInterpreterContextPrefix_OnlyActiveSessions_ShouldReturnNonNull()
    {
        DateTime now = DateTime.UtcNow;
        ChatDockerSession active = CreateSession(1, "s1", "img1", now);
        ChatDockerSession terminated = CreateSession(2, "s2", "img2", now, terminatedAt: now);

        ChatTurn t = new() { ChatDockerSessions = [active, terminated] };

        string? prefix = CodeInterpreterExecutor.BuildCodeInterpreterContextPrefix(
            messageTurns: [t],
            utcNow: now);

        Assert.NotNull(prefix);
        Assert.Contains("[Active Docker Sessions]", prefix);
        Assert.Contains("sessionId: s1", prefix);
        Assert.DoesNotContain("sessionId: s2", prefix);
    }

    [Fact]
    public void CollectCloudFiles_DuplicateNames_ShouldKeepLast()
    {
        DateTime now = DateTime.UtcNow;
        DBFile first = CreateFile(1, "dup.txt", 1);
        DBFile second = CreateFile(2, "dup.txt", 999);
        Step s1 = CreateFileStep(DBChatRole.Assistant, first, second);

        List<DBFile> files = CodeInterpreterExecutor.CollectCloudFiles([s1]);

        DBFile only = Assert.Single(files);
        Assert.Same(second, only);
        Assert.Equal(999, only.Size);
    }

    [Fact]
    public void CollectActiveSessions_DuplicateLabels_ShouldKeepLastActive()
    {
        DateTime now = DateTime.UtcNow;
        ChatDockerSession first = CreateSession(1, "s1", "img1", now);
        ChatDockerSession second = CreateSession(2, "s1", "img2", now, expiresAt: now.AddMinutes(20));

        ChatTurn t = new() { ChatDockerSessions = [first, second] };

        List<ChatDockerSession> sessions = CodeInterpreterExecutor.CollectActiveSessions([t], now);

        ChatDockerSession only = Assert.Single(sessions);
        Assert.Same(second, only);
        Assert.Equal("img2", only.Image);
    }

    [Fact]
    public void BuildCodeInterpreterContextPrefix_UserFile_ShouldIncludeDetails()
    {
        DateTime now = DateTime.UtcNow;
        DBFile photo = CreateFile(1, "photo.png", 123456, "image/png", width: 1920, height: 1080);
        Step step = CreateFileStep(DBChatRole.User, photo);
        ChatTurn t = new() { Steps = [step] };

        string? prefix = CodeInterpreterExecutor.BuildCodeInterpreterContextPrefix(
            messageTurns: [t],
            utcNow: now);

        Assert.NotNull(prefix);
        Assert.Contains("[User Uploaded Files]", prefix);
        Assert.DoesNotContain("[Generated Files]", prefix);
        Assert.Contains("- photo.png (size: 120.56KB, type: image/png, resolution: 1920x1080)", prefix);
        Assert.Contains("overwrite=true", prefix);
    }

    [Fact]
    public void BuildCodeInterpreterContextPrefix_GeneratedFile_ShouldListOnlyFileName()
    {
        DateTime now = DateTime.UtcNow;
        DBFile chart = CreateFile(1, "chart.png", 4242, "image/png", width: 800, height: 600);
        Step step = CreateFileStep(DBChatRole.ToolCall, chart);
        ChatTurn t = new() { Steps = [step] };

        string? prefix = CodeInterpreterExecutor.BuildCodeInterpreterContextPrefix(
            messageTurns: [t],
            utcNow: now);

        Assert.NotNull(prefix);
        Assert.Contains("[Generated Files]", prefix);
        Assert.DoesNotContain("[User Uploaded Files]", prefix);
        Assert.Contains("- chart.png", prefix);
        Assert.DoesNotContain("size:", prefix);
        Assert.DoesNotContain("type:", prefix);
        Assert.DoesNotContain("resolution:", prefix);
        Assert.Contains("recover", prefix);
    }

    [Fact]
    public void BuildCodeInterpreterContextPrefix_MixedFiles_ShouldSeparateUserAndGenerated()
    {
        DateTime now = DateTime.UtcNow;
        DBFile report = CreateFile(1, "report.xlsx", 2048, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        DBFile chart = CreateFile(2, "chart.png", 4242, "image/png", width: 800, height: 600);
        ChatTurn t = new()
        {
            Steps =
            [
                CreateFileStep(DBChatRole.User, report),
                CreateFileStep(DBChatRole.Assistant, chart),
            ],
        };

        string? prefix = CodeInterpreterExecutor.BuildCodeInterpreterContextPrefix(
            messageTurns: [t],
            utcNow: now);

        Assert.NotNull(prefix);
        Assert.Contains("[User Uploaded Files]", prefix);
        Assert.Contains("- report.xlsx (size: 2KB, type: application/vnd.openxmlformats-officedocument.spreadsheetml.sheet)", prefix);
        Assert.Contains("[Generated Files]", prefix);
        Assert.Contains("- chart.png", prefix);
        Assert.DoesNotContain("- chart.png (", prefix);
    }

    [Fact]
    public void BuildCodeInterpreterContextPrefix_GeneratedFilesOverLimit_ShouldKeepRecentAndReportOmitted()
    {
        DateTime now = DateTime.UtcNow;
        List<ChatTurn> turns = [];
        for (int i = 0; i < CodeInterpreterExecutor.MaxGeneratedFilesInContext + 2; i++)
        {
            DBFile file = CreateFile(i + 1, $"gen-{i:00}.txt", 10);
            turns.Add(new ChatTurn
            {
                Steps = [CreateFileStep(DBChatRole.Assistant, file)],
            });
        }

        string? prefix = CodeInterpreterExecutor.BuildCodeInterpreterContextPrefix(
            messageTurns: turns,
            utcNow: now);

        Assert.NotNull(prefix);
        Assert.Contains($"({2} older generated files omitted.)", prefix);
        Assert.DoesNotContain("gen-00.txt", prefix);
        Assert.DoesNotContain("gen-01.txt", prefix);
        Assert.Contains("- gen-02.txt", prefix);
        Assert.Contains($"- gen-{CodeInterpreterExecutor.MaxGeneratedFilesInContext + 1:00}.txt", prefix);
    }

    [Fact]
    public void HistoricalContextTemplate_ShouldStayStable_WhenLaterFilesAppear()
    {
        DateTime now = DateTime.UtcNow;
        DBFile oldFile = CreateFile(1, "old.txt", 10);
        ChatTurn oldTurn = new()
        {
            Steps = [CreateFileStep(DBChatRole.User, oldFile)],
        };
        string oldContext = CodeInterpreterExecutor.BuildCodeInterpreterContextPrefix(
            messageTurns: [oldTurn],
            utcNow: now)!;

        StepContent oldText = StepContent.FromText(
            "first question",
            UserContextTemplate.Build(now, [new UserContextContribution("code_interpreter", oldContext, [1])]));
        Step oldStep = new()
        {
            ChatRoleId = (byte)DBChatRole.User,
            CreatedAt = now,
            StepContents = [oldText],
        };

        string renderedBefore = UserContextTemplate.Render(
            oldText.StepContentText!.ContextTemplate,
            oldText.StepContentText.Content,
            spanId: 1);

        DBFile newFile = CreateFile(2, "new-report.pdf", 20, "application/pdf");
        ChatTurn laterTurn = new()
        {
            Steps = [CreateFileStep(DBChatRole.User, newFile)],
        };
        string laterContext = CodeInterpreterExecutor.BuildCodeInterpreterContextPrefix(
            messageTurns: [oldTurn, laterTurn],
            utcNow: now.AddMinutes(1))!;

        string renderedAfter = UserContextTemplate.Render(
            oldText.StepContentText.ContextTemplate,
            oldText.StepContentText.Content,
            spanId: 1);

        Assert.Contains("new-report.pdf", laterContext);
        Assert.Equal(renderedBefore, renderedAfter);
        Assert.DoesNotContain("new-report.pdf", renderedAfter);
    }
}
