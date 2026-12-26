using Chats.BE.Controllers.Chats.Chats.Dtos;
using Chats.BE.DB.Extensions;
using Chats.BE.Infrastructure.Functional;
using Chats.BE.Services.FileServices;
using Chats.BE.Services.Models.ChatServices.OpenAI;
using Chats.BE.Services.Models.Neutral;
using Chats.DB;
using Chats.DB.Enums;
using Chats.DockerInterface;
using Chats.DockerInterface.Models;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using DBFile = Chats.DB.File;

namespace Chats.BE.Services.CodeInterpreter;

public sealed class CodeInterpreterExecutor(
    IDockerService docker,
    IFileServiceFactory fileServiceFactory,
    FileImageInfoService fileImageInfoService,
    IServiceScopeFactory scopeFactory,
    IOptions<CodePodConfig> codePodConfig,
    IOptions<CodeInterpreterOptions> options,
    ILogger<CodeInterpreterExecutor> logger)
{
    private static readonly AttributedToolRegistry _toolRegistry = new(typeof(CodeInterpreterExecutor));
    internal const string DeliverFileToolName = "deliver_file";
    internal const string ViewImageToolName = "view_image";
    internal const int MaxGeneratedFilesInContext = 20;
    private const string DeliverFileDescription = "Deliver an existing file from a docker session to the user as a downloadable chat attachment. ALWAYS use this tool when the user should receive or download a file; do not copy files to a special directory. One call delivers one explicit file; call again for each file or package multiple files into a single archive first. After it succeeds, refer to the delivered file by name in your reply; do not print sandbox paths or invent download URLs.";
    private const string ViewImageDescription = "Attach an image file from the docker session so a vision model can inspect it.";

    private readonly IDockerService _docker = docker;
    private readonly IFileServiceFactory _fileServiceFactory = fileServiceFactory;
    private readonly FileImageInfoService _fileImageInfoService = fileImageInfoService;
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly CodePodConfig _codePodConfig = codePodConfig.Value;
    private readonly CodeInterpreterOptions _options = options.Value;
    private readonly ILogger<CodeInterpreterExecutor> _logger = logger;

    public sealed record PendingFileArtifact(string SourcePath, string FileName, string ContentType, byte[] Bytes);
    internal enum CloudFileOrigin { UserUploaded, Generated }
    internal sealed record CloudFileEntry(DBFile File, CloudFileOrigin Origin);

    public static readonly string[] ToolNames = _toolRegistry.ToolNames.ToArray();

    public void AddTools(ICollection<ChatTool> tools, bool allowVision = true)
    {
        Dictionary<string, string> placeholders = BuildPlaceholderReplacements();
        foreach (AttributedToolRegistry.ToolDescriptor d in _toolRegistry.Tools)
        {
            if (!allowVision && string.Equals(d.ToolName, ViewImageToolName, StringComparison.Ordinal))
            {
                continue;
            }

            string schemaJson = ReplacePlaceholders(d.SchemaJson, placeholders);
            tools.Add(FunctionTool.Create(d.ToolName, d.Description, schemaJson));
        }
    }

    private Dictionary<string, string> BuildPlaceholderReplacements()
    {
        ResourceLimits defaultLimits = _options.BuildDefaultResourceLimits();
        string defaultMemoryBytesStr = FormatDefaultMemoryBytes(defaultLimits.MemoryBytes);
        string defaultCpuCoresStr = FormatDefaultCpuCores(defaultLimits.CpuCores);
        string defaultMaxProcessesStr = FormatDefaultMaxProcesses(defaultLimits.MaxProcesses);
        string networkModeStr = _options.GetDefaultNetworkMode().ToString().ToLowerInvariant();
        string allowedNetworkModesStr = _options.GetAllowedNetworkModesDisplay();
        string timeoutStr = _options.DefaultTimeoutSeconds?.ToString() ?? "unlimited";

        string defaultImageDisplay = _options.DefaultImage;
        if (!string.IsNullOrWhiteSpace(_options.DefaultImageDescription))
        {
            defaultImageDisplay = $"{defaultImageDisplay} ({_options.DefaultImageDescription})";
        }

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{defaultTimeoutSeconds}"] = timeoutStr,
            ["{defaultMemoryBytes}"] = defaultMemoryBytesStr,
            ["{defaultCpuCores}"] = defaultCpuCoresStr,
            ["{defaultMaxProcesses}"] = defaultMaxProcessesStr,
            ["{defaultNetworkMode}"] = networkModeStr,
            ["{allowedNetworkModes}"] = allowedNetworkModesStr,
            ["{defaultImage}"] = defaultImageDisplay,
        };
    }

    private static string FormatDefaultMemoryBytes(long memoryBytes)
    {
        if (memoryBytes == 0) return "0 (unlimited)";
        return $"{memoryBytes.ToString(CultureInfo.InvariantCulture)} ({BytesFormatter.Format(memoryBytes)})";
    }

    private static string FormatDefaultCpuCores(double cpuCores)
    {
        if (cpuCores == 0) return "0 (unlimited)";
        return cpuCores.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string FormatDefaultMaxProcesses(long maxProcesses)
    {
        if (maxProcesses == 0) return "0 (unlimited)";
        return maxProcesses.ToString(CultureInfo.InvariantCulture);
    }

    internal static string FormatResourceLimits(ResourceLimits limits)
    {
        List<string> parts = [];
        if (limits.MemoryBytes > 0)
        {
            parts.Add($"memory={BytesFormatter.Format(limits.MemoryBytes)}");
        }
        else
        {
            parts.Add("memory=unlimited");
        }

        if (limits.CpuCores > 0)
        {
            parts.Add($"cpu={limits.CpuCores:0.##} cores");
        }
        else
        {
            parts.Add("cpu=unlimited");
        }

        if (limits.MaxProcesses > 0)
        {
            parts.Add($"maxProcesses={limits.MaxProcesses}");
        }
        else
        {
            parts.Add("maxProcesses=unlimited");
        }

        return string.Join(", ", parts);
    }

    internal static string ReplacePlaceholders(string input, Dictionary<string, string> placeholders)
    {
        foreach (KeyValuePair<string, string> kvp in placeholders)
        {
            input = input.Replace(kvp.Key, kvp.Value);
        }
        return input;
    }

    public bool IsCodeInterpreterTool(string toolName)
        => _toolRegistry.Contains(toolName);

    public NeutralSystemMessage BuildSystemMessage(string? existingSystemPrompt)
    {
        StringBuilder sb = new();
        if (!string.IsNullOrWhiteSpace(existingSystemPrompt))
        {
            sb.AppendLine(existingSystemPrompt);
            sb.AppendLine();
        }

        sb.AppendLine("You have access to sandboxed code interpreter environments.");
        sb.AppendLine($"- Working directory: {codePodConfig.Value.WorkDir}");
        sb.AppendLine("- Call create_docker_session to get a sessionId.");
        sb.AppendLine("- Use view_image only to inspect images inside the sandbox; it is not a delivery to the user.");
        sb.AppendLine("- Use deliver_file to deliver an existing file from a session to the user as a downloadable chat attachment; call it for every file the user should receive, even if the file was already inspected with view_image.");
        sb.AppendLine("- The chat UI automatically shows delivered files as download cards. In your reply, refer to delivered files by name only; do not print sandbox paths (/app/...) or invent download URLs.");
        sb.AppendLine("- Before or between non-trivial tool calls, give the user a brief one-sentence progress update. Do not narrate every trivial command.");

        return NeutralSystemMessage.FromText(sb.ToString());
    }

    public string? BuildCloudFilesContextPrefix(IEnumerable<Step> messageSteps)
    {
        List<CloudFileEntry> entries = CollectCloudFileEntries(messageSteps);
        if (entries.Count == 0)
        {
            return null;
        }

        StringBuilder sb = new();
        AppendCloudFileSections(sb, entries);
        return sb.ToString().TrimEnd();
    }

    public string? BuildCodeInterpreterContextPrefix(IEnumerable<ChatTurn> messageTurns)
        => BuildCodeInterpreterContextPrefix(messageTurns, DateTime.UtcNow);

    internal static string? BuildCodeInterpreterContextPrefix(IEnumerable<ChatTurn> messageTurns, DateTime utcNow)
    {
        List<CloudFileEntry> cloudFiles = CollectCloudFileEntries(messageTurns.SelectMany(t => t.Steps));
        List<ChatDockerSession> activeSessions = CollectActiveSessions(messageTurns, utcNow);

        if (cloudFiles.Count == 0 && activeSessions.Count == 0)
        {
            return null;
        }

        StringBuilder sb = new();

        if (cloudFiles.Count > 0)
        {
            AppendCloudFileSections(sb, cloudFiles);
            sb.AppendLine();
        }

        if (activeSessions.Count > 0)
        {
            sb.AppendLine("[Active Docker Sessions]");
            foreach (ChatDockerSession s in activeSessions)
            {
                sb.AppendLine($"- {s.AIReableDockerInfo}");
            }
            sb.AppendLine("Use the sessionId above when calling code interpreter tools.");
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendCloudFileSections(StringBuilder sb, IReadOnlyList<CloudFileEntry> entries)
    {
        List<DBFile> userFiles = [.. entries
            .Where(x => x.Origin == CloudFileOrigin.UserUploaded)
            .Select(x => x.File)];
        List<DBFile> generatedFiles = [.. entries
            .Where(x => x.Origin == CloudFileOrigin.Generated)
            .Select(x => x.File)];

        if (userFiles.Count > 0)
        {
            sb.AppendLine("[User Uploaded Files]");
            foreach (DBFile file in userFiles)
            {
                sb.AppendLine($"- {ToAIModelReadable(file)}");
            }
            sb.AppendLine("Use download_chat_files when you need one of these files in the sandbox. Check the active session first; if the file already exists there, do not download it again unless you intentionally want to replace it (overwrite=true).");
        }

        if (generatedFiles.Count > 0)
        {
            if (userFiles.Count > 0)
            {
                sb.AppendLine();
            }

            int omitted = Math.Max(0, generatedFiles.Count - MaxGeneratedFilesInContext);
            IEnumerable<DBFile> visibleGeneratedFiles = omitted > 0
                ? generatedFiles.TakeLast(MaxGeneratedFilesInContext)
                : generatedFiles;

            sb.AppendLine("[Generated Files]");
            foreach (DBFile file in visibleGeneratedFiles)
            {
                sb.AppendLine($"- {file.FileName}");
            }
            if (omitted > 0)
            {
                sb.AppendLine($"({omitted} older generated files omitted.)");
            }
            sb.AppendLine("Outputs from earlier assistant/tool steps. If an active session exists, they may already be in the sandbox; download them only when you need to modify or recover them.");
        }
    }

    static string ToAIModelReadable(DBFile file)
    {
        List<string> details = [$"size: {HumanizeFileSize(file.Size)}"];
        if (!string.IsNullOrWhiteSpace(file.MediaType))
        {
            details.Add($"type: {file.MediaType}");
        }
        if (file.FileImageInfo != null)
        {
            details.Add($"resolution: {file.FileImageInfo.Width}x{file.FileImageInfo.Height}");
        }
        return $"{file.FileName} ({string.Join(", ", details)})";
    }

    internal static string HumanizeFileSize(long fileSize)
    {
        if (fileSize >= 1024L * 1024 * 1024)
            return $"{fileSize / (1024.0 * 1024 * 1024):0.##}GB";
        if (fileSize >= 1024L * 1024)
            return $"{fileSize / (1024.0 * 1024):0.##}MB";
        if (fileSize >= 1024L)
            return $"{fileSize / 1024.0:0.##}KB";
        return $"{fileSize}B";
    }

    public sealed class TurnContext
    {
        public required IReadOnlyList<ChatTurn> MessageTurns { get; init; }
        public required IReadOnlyList<Step> MessageSteps { get; init; }
        public required ChatTurn CurrentAssistantTurn { get; init; }
        public required int ClientInfoId { get; init; }

        public Dictionary<string, SessionState> SessionsBySessionId { get; } = new(StringComparer.Ordinal);

        public sealed class SessionState
        {
            public required ChatDockerSession DbSession { get; init; }
            public required string[] ShellPrefix { get; init; }
            public bool UsedInThisTurn { get; set; }
            public List<PendingFileArtifact> PendingArtifacts { get; } = [];
            public long PendingArtifactsBytesThisTurn { get; set; }
            public int PendingArtifactsCountThisTurn { get; set; }
            public Dictionary<string, string> ViewedImageHashesThisTurn { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, string> DeliveredFileHashesThisTurn { get; } = new(StringComparer.Ordinal);
        }
    }

    private static string[] ParseShellPrefixCsv(string? csv, bool isWindowsContainer)
    {
        if (!string.IsNullOrWhiteSpace(csv))
        {
            string[] parts = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 0)
            {
                return parts;
            }
        }

        // Fallback for legacy rows (or misconfigured data): use bootstrap shells.
        return isWindowsContainer ? ["cmd", "/c"] : ["/bin/sh", "-lc"];
    }

    private static string ToShellPrefixCsv(string[] shellPrefix)
    {
        if (shellPrefix == null || shellPrefix.Length == 0)
        {
            throw new InvalidOperationException("ShellPrefix is required");
        }
        return string.Join(',', shellPrefix);
    }

    private string ResolveContainerPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("path is required");
        }

        string trimmedPath = path.Trim();
        if (IsAbsoluteContainerPath(trimmedPath))
        {
            return NormalizeAbsoluteContainerPath(trimmedPath);
        }

        return CombineContainerPath(_codePodConfig.WorkDir, trimmedPath);
    }

    private bool IsAbsoluteContainerPath(string path)
    {
        string normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/'))
        {
            return true;
        }

        return _codePodConfig.IsWindowsContainer && IsWindowsDriveAbsolutePath(normalized);
    }

    private static string NormalizeAbsoluteContainerPath(string path)
    {
        string normalized = path.Replace('\\', '/').Trim();
        if (normalized.StartsWith('/'))
        {
            return NormalizeRootedContainerPath(normalized);
        }

        if (!IsWindowsDriveAbsolutePath(normalized))
        {
            return normalized;
        }

        string prefix = normalized[..2];
        string suffix = normalized[2..];
        while (suffix.Contains("//", StringComparison.Ordinal))
        {
            suffix = suffix.Replace("//", "/", StringComparison.Ordinal);
        }

        return prefix + suffix;
    }

    private static bool IsWindowsDriveAbsolutePath(string path)
        => path.Length >= 3
            && IsAsciiLetter(path[0])
            && path[1] == ':'
            && path[2] == '/';

    private static string CombineContainerPath(string basePathNoTrailing, string relativeNoLeading)
    {
        string basePath = NormalizeRootedContainerPath(basePathNoTrailing).TrimEnd('/');
        string relativePath = relativeNoLeading.Replace('\\', '/').Trim().TrimStart('/');

        if (string.IsNullOrEmpty(basePath) || basePath == "/")
        {
            return "/" + relativePath;
        }

        return basePath + "/" + relativePath;
    }

    private static string NormalizeRootedContainerPath(string path)
    {
        string normalized = path.Replace('\\', '/').Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            return "/";
        }

        if (!normalized.StartsWith('/'))
        {
            normalized = "/" + normalized;
        }

        while (normalized.Length > 1 && normalized.Contains("//", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        }

        return normalized;
    }

    private static bool IsAsciiLetter(char c)
        => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    public async IAsyncEnumerable<ToolProgressDelta> ExecuteToolCallAsync(
        TurnContext ctx,
        string toolCallId,
        string toolName,
        string rawJsonArgs,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        AttributedToolRegistry.ToolInvokeResult? inv = null;
        ToolProgressDelta? invokeFailure = null;
        try
        {
            inv = _toolRegistry.Invoke(this, ctx, toolName, rawJsonArgs, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CodeInterpreter tool failed: {toolName}", toolName);
            invokeFailure = new ToolCompletedToolProgressDelta { Result = Result.Fail<string>(ex.Message) };
        }

        if (invokeFailure != null)
        {
            yield return invokeFailure;
            yield break;
        }

        switch (inv)
        {
            case AttributedToolRegistry.ToolInvokeStream s:
                {
                    Exception? streamException = null;
                    ConfiguredCancelableAsyncEnumerable<ToolProgressDelta>.Enumerator enumerator = s.Stream
                        .WithCancellation(cancellationToken)
                        .GetAsyncEnumerator();
                    try
                    {
                        while (true)
                        {
                            bool moved;
                            try
                            {
                                moved = await enumerator.MoveNextAsync();
                            }
                            catch (Exception ex)
                            {
                                streamException = ex;
                                break;
                            }

                            if (!moved)
                            {
                                break;
                            }

                            yield return enumerator.Current;
                        }
                    }
                    finally
                    {
                        await enumerator.DisposeAsync();
                    }

                    if (streamException != null)
                    {
                        _logger.LogWarning(streamException, "CodeInterpreter tool stream failed: {toolName}", toolName);
                        yield return new ToolCompletedToolProgressDelta { Result = Result.Fail<string>(streamException.Message) };
                    }
                    break;
                }

            case AttributedToolRegistry.ToolInvokeTask t:
                {
                    Result<string> r;
                    try
                    {
                        r = await t.Task;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "CodeInterpreter tool task failed: {toolName}", toolName);
                        r = Result.Fail<string>(ex.Message);
                    }
                    yield return new ToolCompletedToolProgressDelta { Result = r };
                    break;
                }

            default:
                yield return new ToolCompletedToolProgressDelta
                {
                    Result = Result.Fail<string>($"Unknown tool invocation result type: {inv?.GetType().Name}")
                };
                break;
        }
    }

    public List<PendingFileArtifact> DrainPendingArtifacts(TurnContext ctx)
    {
        List<PendingFileArtifact> result = [];
        foreach (TurnContext.SessionState state in ctx.SessionsBySessionId.Values)
        {
            if (state.PendingArtifacts.Count == 0) continue;
            result.AddRange(state.PendingArtifacts);
            state.PendingArtifacts.Clear();
            // Keep per-turn byte/count/hash tracking so later tool calls can dedupe and enforce limits.
        }
        return result;
    }

    [ToolFunction("Create a docker session")]
    internal async IAsyncEnumerable<ToolProgressDelta> CreateDockerSession(
        TurnContext ctx,
        [ToolParam("Docker image to use (null means use server default: {defaultImage}).")]
        string? image,
        [ToolParam("Label. If empty, server will use the new container id prefix (first 12 chars).")]
        string? label,
        [ToolParam("Memory limit in bytes (null means use server default: {defaultMemoryBytes}). 0 means unlimited.")]
        long? memoryBytes,
        [ToolParam("CPU limit in cores (null means use server default: {defaultCpuCores}). 0 means unlimited.")]
        double? cpuCores,
        [ToolParam("Max processes (null means use server default: {defaultMaxProcesses}). 0 means unlimited.")]
        long? maxProcesses,
        [ToolParam("Network mode. One of: {allowedNetworkModes}. null means use server default: {defaultNetworkMode}.")]
        [EnumDataType(typeof(NetworkMode))]
        string? networkMode,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        bool hasLabel = !string.IsNullOrWhiteSpace(label);

        // Reuse from in-memory first (only possible when label provided).
        if (hasLabel && ctx.SessionsBySessionId.TryGetValue(label!, out TurnContext.SessionState? existing))
        {
            existing.UsedInThisTurn = true;
            yield return new ToolCompletedToolProgressDelta { Result = Result.Ok(existing.DbSession.AIReableDockerInfo) };
            yield break;
        }

        // Resolve from DB along the ParentId chain of the current generating turn.
        DateTime nowUtc = DateTime.UtcNow;
        ChatDockerSession? dbSession = null;
        if (hasLabel)
        {
            dbSession = ctx.MessageTurns
                .SelectMany(t => t.ChatDockerSessions)
                .LastOrDefault(s => s.TerminatedAt == null && s.ExpiresAt > nowUtc && s.Label == label);
        }

        if (dbSession == null)
        {
            // Build effective limits/network mode.
            ResourceLimits limits = _options.BuildDefaultResourceLimits();
            ResourceLimits max = _options.BuildMaxResourceLimits();
            limits.Validate(max);

            NetworkMode effectiveNetworkMode = _options.GetDefaultNetworkMode();
            if (!string.IsNullOrWhiteSpace(networkMode))
            {
                effectiveNetworkMode = ParseNetworkMode(networkMode);
            }

            NetworkMode maxAllowedNetworkMode = _options.GetMaxAllowedNetworkMode();
            if ((int)effectiveNetworkMode > (int)maxAllowedNetworkMode)
            {
                string allowed = _options.GetAllowedNetworkModesDisplay();
                yield return new ToolCompletedToolProgressDelta
                {
                    Result = Result.Fail<string>(
                        $"Requested networkMode '{effectiveNetworkMode.ToString().ToLowerInvariant()}' exceeds MaxAllowedNetworkMode " +
                        $"'{maxAllowedNetworkMode.ToString().ToLowerInvariant()}'. Allowed: {allowed}.")
                };
                yield break;
            }

            if (memoryBytes != null || cpuCores != null || maxProcesses != null)
            {
                limits = MergeLimitsWithDefaults(memoryBytes, cpuCores, maxProcesses);
                limits.Validate(max);
            }

            string effectiveImage = string.IsNullOrWhiteSpace(image) ? _options.DefaultImage : image;

            // 流式输出镜像拉取进度
            await foreach (CommandOutputEvent ev in _docker.EnsureImageAsync(effectiveImage, cancellationToken))
            {
                switch (ev)
                {
                    case CommandStdoutEvent o:
                        yield return new StdOutToolProgressDelta { StdOutput = o.Data };
                        break;
                    case CommandStderrEvent e:
                        yield return new StdErrorToolProgressDelta { StdError = e.Data };
                        break;
                }
            }

            ContainerInfo container = await _docker.CreateContainerCoreAsync(effectiveImage, limits, effectiveNetworkMode, cancellationToken);

            if (!hasLabel)
            {
                label = ComputeSessionIdFromContainerId(container.ContainerId);

                // Ultra defensive: avoid collisions (extremely unlikely).
                if (ctx.SessionsBySessionId.ContainsKey(label))
                {
                    label = $"{label}{GenerateAlphaFirstToken(4)}";
                }
            }

            DateTime now = nowUtc;
            dbSession = new ChatDockerSession
            {
                OwnerTurnId = ctx.CurrentAssistantTurn.Id,
                OwnerChatId = ctx.CurrentAssistantTurn.ChatId,
                Label = label!,
                ContainerId = container.ContainerId,
                Image = effectiveImage,
                ShellPrefix = ToShellPrefixCsv(container.ShellPrefix),
                Ip = container.Ip,
                MemoryBytes = limits.MemoryBytes == 0 ? null : limits.MemoryBytes,
                CpuCores = limits.CpuCores == 0 ? null : (float)limits.CpuCores,
                MaxProcesses = limits.MaxProcesses == 0 ? null : (short)Math.Min(short.MaxValue, limits.MaxProcesses),
                NetworkMode = (byte)effectiveNetworkMode,
                CreatedAt = now,
                LastActiveAt = now,
                ExpiresAt = now.AddSeconds(_options.SessionIdleTimeoutSeconds),
            };

            using (IServiceScope scope = _scopeFactory.CreateScope())
            {
                ChatsDB db = scope.ServiceProvider.GetRequiredService<ChatsDB>();
                db.ChatDockerSessions.Add(dbSession);
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        TurnContext.SessionState state = new()
        {
            DbSession = dbSession,
            ShellPrefix = ParseShellPrefixCsv(dbSession.ShellPrefix, _codePodConfig.IsWindowsContainer),
            UsedInThisTurn = true,
        };
        ctx.SessionsBySessionId[label!] = state;

        string info = dbSession.AIReableDockerInfo;
        try
        {
            // Try to read skills.md for the AI model (only for newly created/loaded sessions)
            byte[] skillsBytes = await _docker.DownloadFileAsync(dbSession.ContainerId, $"{_codePodConfig.WorkDir}/skills.md", cancellationToken);
            string skillsContent = Encoding.UTF8.GetString(skillsBytes);
            if (!string.IsNullOrWhiteSpace(skillsContent))
            {
                info += $"\n{skillsContent}";
            }
        }
        catch
        {
            // skills.md may not exist, ignore
        }

        yield return new ToolCompletedToolProgressDelta { Result = Result.Ok(info) };
    }

    [ToolFunction("Destroy the docker session")]
    internal async Task<Result<string>> DestroySession(
        TurnContext ctx,
        [Required]
        string sessionId,
        CancellationToken cancellationToken)
    {
        Result<TurnContext.SessionState> ensureResult = await EnsureSession(ctx, sessionId, cancellationToken);
        if (!ensureResult.IsSuccess)
        {
            return Result.Fail<string>(ensureResult.Error!);
        }
        TurnContext.SessionState state = ensureResult.Value!;

        try
        {
            await _docker.DeleteContainerAsync(state.DbSession.ContainerId, cancellationToken);
        }
        catch
        {
            // best-effort
        }

        state.DbSession.TerminatedAt = DateTime.UtcNow;
        await TerminateSession(state.DbSession.Id, cancellationToken);

        ctx.SessionsBySessionId.Remove(sessionId);

        return Result.Ok($"Destroyed session: {sessionId}");
    }

    [ToolFunction("Run a shell command inside the session workdir /app")]
    internal async IAsyncEnumerable<ToolProgressDelta> RunCommand(
        TurnContext ctx,
        [Required]
        string sessionId,
        [ToolParam("Shell command to run")]
        [Required]
        string command,
        [ToolParam("Command timeout seconds (null means use server default).")]
        int? timeoutSeconds,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Result<TurnContext.SessionState> ensureResult = await EnsureSession(ctx, sessionId, cancellationToken);
        if (!ensureResult.IsSuccess)
        {
            yield return new ToolCompletedToolProgressDelta { Result = Result.Fail<string>(ensureResult.Error!) };
            yield break;
        }
        TurnContext.SessionState state = ensureResult.Value!;
        state.UsedInThisTurn = true;
        int timeout = _options.GetEffectiveTimeoutSeconds(timeoutSeconds);

        CommandExitEvent? exit = null;

        Exception? streamException = null;
        ConfiguredCancelableAsyncEnumerable<CommandOutputEvent>.Enumerator enumerator = _docker
            .ExecuteCommandStreamAsync(state.DbSession.ContainerId, state.ShellPrefix, command, _codePodConfig.WorkDir, timeout, cancellationToken)
            .WithCancellation(cancellationToken)
            .GetAsyncEnumerator();
        try
        {
            while (true)
            {
                bool moved;
                try
                {
                    moved = await enumerator.MoveNextAsync();
                }
                catch (Exception ex)
                {
                    streamException = ex;
                    break;
                }

                if (!moved)
                {
                    break;
                }

                CommandOutputEvent ev = enumerator.Current;
                switch (ev)
                {
                    case CommandStdoutEvent o:
                        yield return new StdOutToolProgressDelta { StdOutput = o.Data };
                        break;
                    case CommandStderrEvent e:
                        yield return new StdErrorToolProgressDelta { StdError = e.Data };
                        break;
                    case CommandExitEvent x:
                        exit = x;
                        break;
                }
            }
        }
        finally
        {
            await enumerator.DisposeAsync();
        }

        if (streamException != null)
        {
            yield return new ToolCompletedToolProgressDelta { Result = Result.Fail<string>(streamException.Message) };
            yield break;
        }

        if (exit == null)
        {
            yield return new ToolCompletedToolProgressDelta
            {
                Result = Result.Fail<string>("Command stream ended without exit event")
            };
            yield break;
        }

        // DockerService 已保证 exit 事件与 ExecuteCommandAsync 返回完全一致（包含 truncate/IsTruncated）。
        // RunCommand 只负责把 CommandExitEvent 格式化为旧 run_command 的文本输出。
        string output = CommandExitEventFormatter.FormatForRunCommand(exit);

        await TouchSession(state.DbSession.Id, cancellationToken);

        yield return new ToolCompletedToolProgressDelta
        {
            Result = exit.ExitCode == 0 ? Result.Ok(output) : Result.Fail<string>(output)
        };
    }

    [ToolFunction("Write a file under /app")]
    internal async Task<Result<string>> WriteFile(
        TurnContext ctx,
        [Required]
        string sessionId,
        [ToolParam("Path under /app."), Required]
        string path,
        [ToolParam("Text content(written as UTF-8)"), Required]
        string text,
        CancellationToken cancellationToken)
    {
        Result<TurnContext.SessionState> ensureResult = await EnsureSession(ctx, sessionId, cancellationToken);
        if (!ensureResult.IsSuccess)
        {
            return Result.Fail<string>(ensureResult.Error!);
        }
        TurnContext.SessionState state = ensureResult.Value!;
        state.UsedInThisTurn = true;

        string resolvedPath = ResolveContainerPath(path);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await _docker.UploadFileAsync(state.DbSession.ContainerId, resolvedPath, bytes, cancellationToken);
        await TouchSession(state.DbSession.Id, cancellationToken);

        int lineCount = string.IsNullOrEmpty(text) ? 0 : text.Split(["\r\n", "\n"], StringSplitOptions.None).Length;
        return Result.Ok($"Wrote {lineCount} lines to {resolvedPath}");
    }

    [ToolFunction(DeliverFileDescription)]
    internal async Task<Result<string>> DeliverFile(
        TurnContext ctx,
        [Required]
        [ToolParam("Session id returned by create_docker_session.")]
        string sessionId,
        [Required]
        [ToolParam("Path of the existing file inside the docker session. Relative paths are resolved under the work directory.")]
        string path,
        [ToolParam("Optional display and download file name. Defaults to the source file's base name.")]
        string? fileName,
        CancellationToken cancellationToken)
    {
        Result<TurnContext.SessionState> ensureResult = await EnsureSession(ctx, sessionId, cancellationToken);
        if (!ensureResult.IsSuccess)
        {
            return Result.Fail<string>(ensureResult.Error!);
        }

        TurnContext.SessionState state = ensureResult.Value!;
        state.UsedInThisTurn = true;

        string resolvedPath = ResolveContainerPath(path);
        string sourceName = Path.GetFileName(resolvedPath);
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            return Result.Fail<string>("deliver_file expects a file path, not a directory.");
        }

        string displayName = sourceName;
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            displayName = fileName.Trim();
            if (displayName is "." or ".."
                || displayName.Contains('/')
                || displayName.Contains('\\')
                || displayName.Any(char.IsControl))
            {
                return Result.Fail<string>("fileName must be a simple file name without path separators.");
            }
        }

        if (displayName.Length > 200)
        {
            return Result.Fail<string>("fileName must be 200 characters or fewer.");
        }

        FileEntry? fileEntry = await TryGetFileEntry(state.DbSession.ContainerId, resolvedPath, cancellationToken);
        if (fileEntry != null)
        {
            if (fileEntry.IsDirectory)
            {
                return Result.Fail<string>($"'{sourceName}' is a directory. deliver_file expects a file path.");
            }

            if (fileEntry.Size <= 0)
            {
                return Result.Fail<string>($"'{sourceName}' is empty and cannot be delivered.");
            }

            if (_options.MaxSingleUploadBytes is long maxSingleUploadBytes && fileEntry.Size > maxSingleUploadBytes)
            {
                return Result.Fail<string>($"'{sourceName}' is too large to deliver ({HumanizeFileSize(fileEntry.Size)} > {HumanizeFileSize(maxSingleUploadBytes)}).");
            }
        }

        byte[] bytes;
        try
        {
            bytes = await _docker.DownloadFileAsync(state.DbSession.ContainerId, resolvedPath, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to download file from session {sessionId}: {path}", sessionId, resolvedPath);
            return Result.Fail<string>($"Failed to read '{sourceName}' from the docker session. Make sure the file exists at {resolvedPath}.");
        }

        if (bytes.Length == 0)
        {
            return Result.Fail<string>($"'{sourceName}' is empty and cannot be delivered.");
        }

        if (_options.MaxSingleUploadBytes is long maxBytes && bytes.Length > maxBytes)
        {
            return Result.Fail<string>($"'{sourceName}' is too large to deliver ({HumanizeFileSize(bytes.Length)} > {HumanizeFileSize(maxBytes)}).");
        }

        string contentType = GuessContentType(displayName);
        if (!TryAddPendingArtifact(state, state.DeliveredFileHashesThisTurn, resolvedPath, displayName, contentType, bytes, out bool alreadyAttached, out string? limitError))
        {
            return Result.Fail<string>(limitError!);
        }

        await TouchSession(state.DbSession.Id, cancellationToken);

        if (alreadyAttached)
        {
            return Result.Ok($"Already delivered in this turn: {displayName} ({HumanizeFileSize(bytes.Length)}, {contentType}); the same content is already attached.");
        }

        return Result.Ok($"Delivered to user: {displayName} ({HumanizeFileSize(bytes.Length)}, {contentType}).");
    }

    [ToolFunction("Download cloud files (from chat history) into /app")]
    internal async Task<Result<string>> DownloadChatFiles(
        TurnContext ctx,
        [Required]
        string sessionId,
        [ToolParam("Wildcard patterns matching cloud file names.")]
        [MinLength(1)]
        string[] patterns,
        [ToolParam("Overwrite files that already exist in the session. Defaults to false.")]
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        Result<TurnContext.SessionState> ensureResult = await EnsureSession(ctx, sessionId, cancellationToken);
        if (!ensureResult.IsSuccess)
        {
            return Result.Fail<string>(ensureResult.Error!);
        }
        TurnContext.SessionState state = ensureResult.Value!;
        state.UsedInThisTurn = true;

        List<string> patternsList = patterns.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (patternsList.Count == 0) return Result.Fail<string>("patterns is required");

        List<DBFile> cloudFiles = CollectCloudFiles(ctx.MessageSteps);
        List<DBFile> downloaded = [];
        List<DBFile> skipped = [];

        foreach (DBFile file in cloudFiles)
        {
            if (!patternsList.Any(p => WildcardMatcher.IsMatch(p, file.FileName))) continue;

            string targetPath = ResolveContainerPath(file.FileName);
            if (!overwrite)
            {
                FileEntry? existing = await TryGetFileEntry(state.DbSession.ContainerId, targetPath, cancellationToken);
                if (existing != null)
                {
                    skipped.Add(file);
                    continue;
                }
            }

            IFileService fs = _fileServiceFactory.Create(file.FileService);
            await using Stream s = await fs.Download(file.StorageKey, cancellationToken);
            using MemoryStream ms = new();
            await s.CopyToAsync(ms, cancellationToken);
            byte[] bytes = ms.ToArray();

            await _docker.UploadFileAsync(state.DbSession.ContainerId, targetPath, bytes, cancellationToken);

            downloaded.Add(file);
        }

        await TouchSession(state.DbSession.Id, cancellationToken);

        if (downloaded.Count == 0 && skipped.Count == 0)
        {
            return Result.Ok("No files matched the given patterns.");
        }

        StringBuilder sb = new();
        if (downloaded.Count > 0)
        {
            sb.AppendLine("Downloaded:");
            foreach (DBFile file in downloaded)
            {
                sb.AppendLine($"- {ToAIModelReadable(file)}");
            }
        }

        if (skipped.Count > 0)
        {
            if (downloaded.Count > 0)
            {
                sb.AppendLine();
            }
            sb.AppendLine("Already present (skipped; pass overwrite=true to replace):");
            foreach (DBFile file in skipped)
            {
                sb.AppendLine($"- {ToAIModelReadable(file)}");
            }
        }

        return Result.Ok(sb.ToString().TrimEnd());
    }

    [ToolFunction(ViewImageDescription)]
    internal async Task<Result<string>> ViewImage(
        TurnContext ctx,
        [Required]
        string sessionId,
        [ToolParam("Image path inside the docker session. Relative paths are resolved under work directory."), Required]
        string path,
        CancellationToken cancellationToken)
    {
        Result<TurnContext.SessionState> ensureResult = await EnsureSession(ctx, sessionId, cancellationToken);
        if (!ensureResult.IsSuccess)
        {
            return Result.Fail<string>(ensureResult.Error!);
        }

        TurnContext.SessionState state = ensureResult.Value!;
        state.UsedInThisTurn = true;

        string resolvedPath = ResolveContainerPath(path);
        string fileName = Path.GetFileName(resolvedPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return Result.Fail<string>("view_image expects a file path, not a directory.");
        }

        string contentType = GuessContentType(fileName);
        if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return Result.Fail<string>($"'{fileName}' does not look like an image file.");
        }

        if (contentType.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase))
        {
            return Result.Fail<string>($"'{fileName}' is not a supported raster image.");
        }

        FileEntry? fileEntry = await TryGetFileEntry(state.DbSession.ContainerId, resolvedPath, cancellationToken);
        if (fileEntry != null)
        {
            if (fileEntry.IsDirectory)
            {
                return Result.Fail<string>("view_image expects a file path, not a directory.");
            }

            if (fileEntry.Size <= 0)
            {
                return Result.Fail<string>($"'{fileName}' is empty.");
            }

            if (_options.MaxSingleUploadBytes is long maxSingleUploadBytes && fileEntry.Size > maxSingleUploadBytes)
            {
                return Result.Fail<string>($"'{fileName}' is too large to view ({HumanizeFileSize(fileEntry.Size)} > {HumanizeFileSize(maxSingleUploadBytes)}).");
            }
        }

        byte[] bytes;
        try
        {
            bytes = await _docker.DownloadFileAsync(state.DbSession.ContainerId, resolvedPath, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to download image file from session {sessionId}: {path}", sessionId, resolvedPath);
            return Result.Fail<string>($"Failed to read '{fileName}' from the docker session.");
        }

        if (bytes.Length == 0)
        {
            return Result.Fail<string>($"'{fileName}' is empty.");
        }

        if (_options.MaxSingleUploadBytes is long maxBytes && bytes.Length > maxBytes)
        {
            return Result.Fail<string>($"'{fileName}' is too large to view ({HumanizeFileSize(bytes.Length)} > {HumanizeFileSize(maxBytes)}).");
        }

        FileImageInfo? imageInfo = _fileImageInfoService.GetImageInfo(fileName, contentType, bytes);
        if (imageInfo == null)
        {
            return Result.Fail<string>($"'{fileName}' is not a valid image file.");
        }

        if (!TryAddPendingArtifact(state, state.ViewedImageHashesThisTurn, resolvedPath, fileName, contentType, bytes, out bool alreadyAttached, out string? limitError))
        {
            return Result.Fail<string>(limitError!);
        }

        await TouchSession(state.DbSession.Id, cancellationToken);

        if (alreadyAttached)
        {
            return Result.Ok($"Image already attached in this turn: {fileName} ({imageInfo.Width}x{imageInfo.Height}).");
        }

        return Result.Ok($"Attached image {fileName} ({imageInfo.Width}x{imageInfo.Height}) for the next model step. Use deliver_file if the user should receive it as a downloadable attachment.");
    }

    internal static List<DBFile> CollectCloudFiles(IEnumerable<Step> steps)
        => [.. CollectCloudFileEntries(steps).Select(x => x.File)];

    internal static List<CloudFileEntry> CollectCloudFileEntries(IEnumerable<Step> steps)
    {
        Dictionary<string, (CloudFileEntry Entry, int Order)> byName = new(StringComparer.Ordinal);
        int order = 0;

        foreach (Step step in steps)
        {
            if (step.StepContents == null) continue;
            CloudFileOrigin origin = step.ChatRoleId == (byte)DBChatRole.User
                ? CloudFileOrigin.UserUploaded
                : CloudFileOrigin.Generated;

            foreach (StepContent sc in step.StepContents)
            {
                DBFile? f = sc.StepContentFile?.File;
                if (f == null) continue;
                byName[f.FileName] = (new CloudFileEntry(f, origin), order++);
            }
        }

        return [.. byName.Values
            .OrderBy(x => x.Order)
            .Select(x => x.Entry)];
    }

    internal static List<ChatDockerSession> CollectActiveSessions(IEnumerable<ChatTurn> turns, DateTime utcNow)
    {
        Dictionary<string, ChatDockerSession> byLabel = new(StringComparer.Ordinal);

        foreach (ChatDockerSession s in turns.SelectMany(t => t.ChatDockerSessions))
        {
            if (string.IsNullOrWhiteSpace(s.Label)) continue;
            if (s.TerminatedAt != null) continue;
            if (s.ExpiresAt <= utcNow) continue;

            // keep the last one by traversal order
            byLabel[s.Label] = s;
        }

        return [.. byLabel.Values];
    }

    private async Task<Result<TurnContext.SessionState>> EnsureSession(TurnContext ctx, string sessionId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Fail<TurnContext.SessionState>("sessionId is required");
        }

        if (!ctx.SessionsBySessionId.TryGetValue(sessionId, out TurnContext.SessionState? state))
        {
            // First, check if session exists (regardless of state)
            ChatDockerSession? dbSession = ctx.MessageTurns
                .SelectMany(t => t.ChatDockerSessions)
                .LastOrDefault(s => s.Label == sessionId);

            if (dbSession == null)
            {
                return Result.Fail<TurnContext.SessionState>($"Session not found in this turn: {sessionId}. Call create_docker_session first.");
            }

            DateTime nowUtc = DateTime.UtcNow;

            // Check if session was destroyed
            if (dbSession.TerminatedAt != null)
            {
                return Result.Fail<TurnContext.SessionState>($"Session '{sessionId}' was destroyed at {dbSession.TerminatedAt:yyyy-MM-dd HH:mm:ss} UTC. Create a new session.");
            }

            // Check if session has expired
            if (dbSession.ExpiresAt <= nowUtc)
            {
                return Result.Fail<TurnContext.SessionState>($"Session '{sessionId}' expired at {dbSession.ExpiresAt:yyyy-MM-dd HH:mm:ss} UTC. Create a new session.");
            }

            // Session is active
            state = new TurnContext.SessionState()
            {
                DbSession = dbSession,
                ShellPrefix = ParseShellPrefixCsv(dbSession.ShellPrefix, _codePodConfig.IsWindowsContainer),
                UsedInThisTurn = true,
            };
            ctx.SessionsBySessionId[sessionId] = state;
        }

        return Result.Ok(state);
    }

    private static string ComputeSessionIdFromContainerId(string containerId)
    {
        if (string.IsNullOrWhiteSpace(containerId))
        {
            throw new InvalidOperationException("ContainerId is empty");
        }

        string v = containerId.Trim();
        int lastColon = v.LastIndexOf(':');
        if (lastColon >= 0 && lastColon + 1 < v.Length)
        {
            v = v[(lastColon + 1)..];
        }

        int len = Math.Min(12, v.Length);
        if (len <= 0) throw new InvalidOperationException("ContainerId is invalid");
        return v[..len];
    }

    private ResourceLimits MergeLimitsWithDefaults(long? memoryBytes, double? cpuCores, long? maxProcesses)
    {
        ResourceLimits defaults = _options.BuildDefaultResourceLimits();
        ResourceLimits merged = defaults.Clone();

        // null means use server default (not unlimited) per user request.
        if (memoryBytes != null) merged.MemoryBytes = memoryBytes.Value;
        if (cpuCores != null) merged.CpuCores = cpuCores.Value;
        if (maxProcesses != null) merged.MaxProcesses = maxProcesses.Value;

        // If config default is unlimited (0), keep it.
        return merged;
    }

    private async Task TouchSession(long dockerSessionId, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        using IServiceScope scope = _scopeFactory.CreateScope();
        ChatsDB db = scope.ServiceProvider.GetRequiredService<ChatsDB>();

        // In-Memory provider doesn't support ExecuteUpdateAsync, use fallback
        if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory")
        {
            ChatDockerSession? session = await db.ChatDockerSessions
                .FirstOrDefaultAsync(x => x.Id == dockerSessionId, cancellationToken);
            if (session != null)
            {
                session.LastActiveAt = now;
                session.ExpiresAt = now.AddSeconds(_options.SessionIdleTimeoutSeconds);
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        else
        {
            await db.ChatDockerSessions
                .Where(x => x.Id == dockerSessionId)
                .ExecuteUpdateAsync(x => x
                    .SetProperty(v => v.LastActiveAt, now)
                    .SetProperty(v => v.ExpiresAt, now.AddSeconds(_options.SessionIdleTimeoutSeconds)), cancellationToken);
        }
    }

    private async Task TerminateSession(long dockerSessionId, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        using IServiceScope scope = _scopeFactory.CreateScope();
        ChatsDB db = scope.ServiceProvider.GetRequiredService<ChatsDB>();

        // In-Memory provider doesn't support ExecuteUpdateAsync, use fallback
        if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory")
        {
            ChatDockerSession? session = await db.ChatDockerSessions
                .FirstOrDefaultAsync(x => x.Id == dockerSessionId, cancellationToken);
            if (session != null)
            {
                session.TerminatedAt = now;
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        else
        {
            await db.ChatDockerSessions
                .Where(x => x.Id == dockerSessionId)
                .ExecuteUpdateAsync(x => x
                    .SetProperty(v => v.TerminatedAt, now), cancellationToken);
        }
    }

    private async Task<FileEntry?> TryGetFileEntry(string containerId, string path, CancellationToken cancellationToken)
    {
        string normalizedPath = path.Replace('\\', '/');
        string? directoryPath = Path.GetDirectoryName(normalizedPath.Replace('/', Path.DirectorySeparatorChar))?.Replace('\\', '/');
        directoryPath = string.IsNullOrWhiteSpace(directoryPath)
            ? "/"
            : IsWindowsDriveAbsolutePath(directoryPath)
                ? NormalizeAbsoluteContainerPath(directoryPath)
                : NormalizeRootedContainerPath(directoryPath);

        try
        {
            List<FileEntry> entries = await _docker.ListDirectoryAsync(containerId, directoryPath, cancellationToken);
            return entries.FirstOrDefault(x => string.Equals(x.Path.Replace('\\', '/'), normalizedPath, StringComparison.Ordinal));
        }
        catch
        {
            return null;
        }
    }

    private bool TryAddPendingArtifact(
        TurnContext.SessionState state,
        Dictionary<string, string> hashesThisTurn,
        string sourcePath,
        string fileName,
        string contentType,
        byte[] bytes,
        out bool alreadyAttached,
        out string? error)
    {
        alreadyAttached = false;
        error = null;

        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (hashesThisTurn.TryGetValue(sourcePath, out string? existingHash)
            && string.Equals(existingHash, hash, StringComparison.Ordinal))
        {
            alreadyAttached = true;
            return true;
        }

        if (_options.MaxArtifactsFilesToUpload <= 0
            || state.PendingArtifactsCountThisTurn >= _options.MaxArtifactsFilesToUpload)
        {
            error = $"File delivery limit for this turn was exceeded (max {_options.MaxArtifactsFilesToUpload} files).";
            return false;
        }

        if (_options.MaxTotalUploadBytesPerTurn is long maxTotalBytes
            && state.PendingArtifactsBytesThisTurn + bytes.Length > maxTotalBytes)
        {
            error = $"File delivery limit for this turn was exceeded ({HumanizeFileSize(state.PendingArtifactsBytesThisTurn + bytes.Length)} > {HumanizeFileSize(maxTotalBytes)}).";
            return false;
        }

        state.PendingArtifacts.Add(new PendingFileArtifact(sourcePath, fileName, contentType, bytes));
        hashesThisTurn[sourcePath] = hash;
        state.PendingArtifactsBytesThisTurn += bytes.Length;
        state.PendingArtifactsCountThisTurn++;
        return true;
    }

    private static string GuessContentType(string fileName)
    {
        FileExtensionContentTypeProvider p = new();
        return p.TryGetContentType(fileName, out string? ct) ? ct! : "application/octet-stream";
    }

    private static NetworkMode ParseNetworkMode(string v)
    {
        if (string.IsNullOrWhiteSpace(v))
        {
            throw new InvalidOperationException("networkMode must be a string: none|bridge|host");
        }

        return v.Trim().ToLowerInvariant() switch
        {
            "none" => NetworkMode.None,
            "bridge" => NetworkMode.Bridge,
            "host" => NetworkMode.Host,
            _ => throw new InvalidOperationException($"Invalid networkMode '{v}'. Expected: none|bridge|host")
        };
    }

    private static string GenerateAlphaFirstToken(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        const string alphanum = letters + "0123456789";

        Span<char> buffer = stackalloc char[length];
        buffer[0] = letters[RandomNumberGenerator.GetInt32(letters.Length)];
        for (int i = 1; i < length; i++)
        {
            buffer[i] = alphanum[RandomNumberGenerator.GetInt32(alphanum.Length)];
        }
        return new string(buffer);
    }
}
