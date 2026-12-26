using Chats.BE.Services.Configs;
using Chats.BE.Services.Sessions;
using Chats.BE.Services.UrlEncryption;
using System.Diagnostics;
using System.Security.Claims;
using System.Text;

namespace Chats.BE.Services.RequestTracing;

/// <summary>
/// Records outbound Responses API WebSocket exchanges (one RequestTrace row per response.create step)
/// into the existing RequestTrace pipeline without blocking or buffering the WebSocket stream.
/// </summary>
public sealed class ResponseWebSocketTraceRecorder(
    IRequestTraceConfigProvider configProvider,
    IRequestTraceQueue queue,
    IHttpContextAccessor httpContextAccessor,
    IUrlEncryptionService idEncryption,
    ILogger<ResponseWebSocketTraceRecorder> logger)
{
    public const string WebSocketMethod = "WS";
    public const string WebSocketContentType = "application/json";
    public const short SwitchingProtocolsStatusCode = 101;

    public ResponseWebSocketTraceScope? Begin(string url, IReadOnlyDictionary<string, string> headers)
    {
        try
        {
            RequestTraceConfig config = configProvider.GetOutboundConfig();
            if (!RequestTraceHelper.IsEnabledAndSampled(config))
            {
                return null;
            }

            string source = HttpClientNames.ChatServiceResponseApiWebSocket;
            string redactedUrl = RequestTraceHelper.RedactUrlQueryParameters(url, config.Headers.RedactUrlParameters);
            if (!RequestTraceHelper.MatchRequestStageFilters(config.Filters, source, WebSocketMethod, url))
            {
                return null;
            }

            Guid logId = Guid.CreateVersion7();
            DateTime startedAt = DateTime.UtcNow;
            long startTick = Stopwatch.GetTimestamp();
            int? userId = TryGetUserId(httpContextAccessor.HttpContext?.User, idEncryption);
            string? traceId = httpContextAccessor.HttpContext?.TraceIdentifier;

            string requestHeaders = RequestTraceHelper.FormatHeaders(
                headers.Select(x => new KeyValuePair<string, IEnumerable<string>>(x.Key, [x.Value])),
                config.Headers.IncludeRequestHeaders,
                config.Headers.RedactRequestHeaders);

            RequestTraceRequestHeaderWriteModel requestHeaderModel = new()
            {
                LogId = logId,
                StartedAt = startedAt,
                ScheduledDeleteAt = RequestTraceHelper.ResolveScheduledDeleteAt(startedAt, config.RetentionDays),
                Direction = RequestTraceDirection.Outbound,
                Source = source,
                UserId = userId,
                TraceId = traceId,
                Method = WebSocketMethod,
                Url = redactedUrl,
                RequestContentType = WebSocketContentType,
                RequestHeaders = requestHeaders,
            };

            if (!queue.TryEnqueueRequestHeader(requestHeaderModel))
            {
                LogDrop("request-header", logId, traceId);
            }

            return new ResponseWebSocketTraceScope(
                config,
                queue,
                logger,
                logId,
                startedAt,
                startTick,
                source,
                url,
                redactedUrl,
                userId,
                traceId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to begin outbound WebSocket request trace and it is ignored.");
            return null;
        }
    }

    private void LogDrop(string eventName, Guid logId, string? traceId)
    {
        logger.LogWarning(
            "Request trace queue dropped an outbound WebSocket {EventName} event. logId={logId}, traceId={traceId}, dropped={dropped}, queued={queued}, highWatermark={highWatermark}",
            eventName, logId, traceId, queue.DroppedCount, queue.QueuedCount, queue.QueueHighWatermark);
    }

    private static int? TryGetUserId(ClaimsPrincipal? user, IUrlEncryptionService idEncryption)
    {
        if (user == null)
        {
            return null;
        }

        string? encryptedUserId = user.FindFirstValue(JwtPropertyKeys.UserId);
        return idEncryption.DecryptUserIdOrNull(encryptedUserId);
    }
}

public sealed class ResponseWebSocketTraceScope : IDisposable
{
    private readonly RequestTraceConfig _config;
    private readonly IRequestTraceQueue _queue;
    private readonly ILogger _logger;
    private readonly Guid _logId;
    private readonly DateTime _startedAt;
    private readonly long _startTick;
    private readonly string _source;
    private readonly string _rawUrl;
    private readonly string _redactedUrl;
    private readonly int? _userId;
    private readonly string? _traceId;
    private readonly int _rawCaptureLimit;
    private int _finalized;

    internal ResponseWebSocketTraceScope(
        RequestTraceConfig config,
        IRequestTraceQueue queue,
        ILogger logger,
        Guid logId,
        DateTime startedAt,
        long startTick,
        string source,
        string rawUrl,
        string redactedUrl,
        int? userId,
        string? traceId)
    {
        _config = config;
        _queue = queue;
        _logger = logger;
        _logId = logId;
        _startedAt = startedAt;
        _startTick = startTick;
        _source = source;
        _rawUrl = rawUrl;
        _redactedUrl = redactedUrl;
        _userId = userId;
        _traceId = traceId;
        _rawCaptureLimit = RequestTraceHelper.ResolveRawCaptureLimit(null);
    }

    public void SetRequestBody(string body, string contentType = ResponseWebSocketTraceRecorder.WebSocketContentType)
    {
        try
        {
            if (Volatile.Read(ref _finalized) != 0)
            {
                return;
            }

            if (!_config.Body.CaptureRequestBody && !_config.Body.CaptureRawRequestBody)
            {
                return;
            }

            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            (string? text, int? originalLength) = _config.Body.CaptureRequestBody
                ? RequestTraceHelper.DecodeTextBody(
                    bodyBytes,
                    _config.Body.MaxTextCharsForTruncate,
                    contentEncoding: null,
                    _config.Body.AllowedContentTypes,
                    contentType,
                    _config.Body.RedactJsonFields)
                : (null, null);

            RequestTraceRequestBodyWriteModel model = new()
            {
                LogId = _logId,
                StartedAt = _startedAt,
                RequestBodyAt = DateTime.UtcNow,
                Direction = RequestTraceDirection.Outbound,
                Source = _source,
                UserId = _userId,
                TraceId = _traceId,
                Method = ResponseWebSocketTraceRecorder.WebSocketMethod,
                Url = _redactedUrl,
                RequestContentType = contentType,
                RawRequestBodyBytes = bodyBytes.Length,
                RequestBodyLength = originalLength ?? bodyBytes.Length,
                RequestBody = text,
                RequestBodyRaw = _config.Body.CaptureRawRequestBody ? LimitRawBytes(bodyBytes) : null,
            };

            if (!_queue.TryEnqueueRequestBody(model))
            {
                LogDrop("request-body");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to trace outbound WebSocket request body and it is ignored. logId={logId}", _logId);
        }
    }

    public void Complete(string? responseBody)
    {
        if (Interlocked.Exchange(ref _finalized, 1) != 0)
        {
            return;
        }

        try
        {
            short statusCode = ResponseWebSocketTraceRecorder.SwitchingProtocolsStatusCode;
            int durationMs = (int)Stopwatch.GetElapsedTime(_startTick, Stopwatch.GetTimestamp()).TotalMilliseconds;
            if (!RequestTraceHelper.MatchResponseStageFilters(_config.Filters, _source, ResponseWebSocketTraceRecorder.WebSocketMethod, _rawUrl, statusCode, durationMs))
            {
                EnqueueDelete();
                return;
            }

            EnqueueResponseHeader(statusCode, responseContentType: ResponseWebSocketTraceRecorder.WebSocketContentType);
            EnqueueResponseBody(statusCode, responseBody);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to complete outbound WebSocket request trace and it is ignored. logId={logId}", _logId);
        }
    }

    public void Fail(Exception exception, string? responseBody = null)
    {
        if (Interlocked.Exchange(ref _finalized, 1) != 0)
        {
            return;
        }

        try
        {
            short? statusCode = responseBody != null ? ResponseWebSocketTraceRecorder.SwitchingProtocolsStatusCode : null;
            int durationMs = (int)Stopwatch.GetElapsedTime(_startTick, Stopwatch.GetTimestamp()).TotalMilliseconds;
            if (!RequestTraceHelper.MatchResponseStageFilters(_config.Filters, _source, ResponseWebSocketTraceRecorder.WebSocketMethod, _rawUrl, statusCode, durationMs))
            {
                EnqueueDelete();
                return;
            }

            EnqueueResponseHeader(statusCode, responseBody != null ? ResponseWebSocketTraceRecorder.WebSocketContentType : null);
            EnqueueResponseBody(statusCode, responseBody);

            RequestTraceExceptionWriteModel exceptionModel = new()
            {
                LogId = _logId,
                StartedAt = _startedAt,
                ExceptionAt = DateTime.UtcNow,
                Direction = RequestTraceDirection.Outbound,
                Source = _source,
                UserId = _userId,
                TraceId = _traceId,
                Method = ResponseWebSocketTraceRecorder.WebSocketMethod,
                Url = _redactedUrl,
                ResponseContentType = responseBody != null ? ResponseWebSocketTraceRecorder.WebSocketContentType : null,
                StatusCode = statusCode,
                ErrorType = exception.GetType().Name,
                ErrorMessage = exception.ToString(),
            };

            if (!_queue.TryEnqueueException(exceptionModel))
            {
                LogDrop("exception");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to trace outbound WebSocket exception and it is ignored. logId={logId}", _logId);
        }
    }

    public void Dispose()
    {
        if (Volatile.Read(ref _finalized) == 0)
        {
            Fail(new OperationCanceledException("WebSocket request trace ended before completion."));
        }
    }

    private void EnqueueResponseHeader(short? statusCode, string? responseContentType)
    {
        RequestTraceResponseHeaderWriteModel model = new()
        {
            LogId = _logId,
            StartedAt = _startedAt,
            ResponseHeaderAt = DateTime.UtcNow,
            Direction = RequestTraceDirection.Outbound,
            Source = _source,
            UserId = _userId,
            TraceId = _traceId,
            Method = ResponseWebSocketTraceRecorder.WebSocketMethod,
            Url = _redactedUrl,
            ResponseContentType = responseContentType,
            StatusCode = statusCode,
            ErrorType = null,
            ErrorMessage = null,
            ResponseHeaders = null,
        };

        if (!_queue.TryEnqueueResponseHeader(model))
        {
            LogDrop("response-header");
        }
    }

    private void EnqueueResponseBody(short? statusCode, string? responseBody)
    {
        if (!_config.Body.CaptureResponseBody && !_config.Body.CaptureRawResponseBody)
        {
            return;
        }

        byte[]? bodyBytes = responseBody != null ? Encoding.UTF8.GetBytes(responseBody) : null;
        (string? text, int? originalLength) = _config.Body.CaptureResponseBody && bodyBytes != null
            ? RequestTraceHelper.DecodeTextBody(
                bodyBytes,
                _config.Body.MaxTextCharsForTruncate,
                contentEncoding: null,
                _config.Body.AllowedContentTypes,
                ResponseWebSocketTraceRecorder.WebSocketContentType,
                _config.Body.RedactJsonFields)
            : (null, null);

        RequestTraceResponseBodyWriteModel model = new()
        {
            LogId = _logId,
            StartedAt = _startedAt,
            ResponseBodyAt = DateTime.UtcNow,
            Direction = RequestTraceDirection.Outbound,
            Source = _source,
            UserId = _userId,
            TraceId = _traceId,
            Method = ResponseWebSocketTraceRecorder.WebSocketMethod,
            Url = _redactedUrl,
            ResponseContentType = responseBody != null ? ResponseWebSocketTraceRecorder.WebSocketContentType : null,
            StatusCode = statusCode,
            RawResponseBodyBytes = bodyBytes?.Length ?? 0,
            ResponseBodyLength = originalLength ?? bodyBytes?.Length ?? 0,
            ResponseBody = text,
            ResponseBodyRaw = _config.Body.CaptureRawResponseBody && bodyBytes != null ? LimitRawBytes(bodyBytes) : null,
        };

        if (!_queue.TryEnqueueResponseBody(model))
        {
            LogDrop("response-body");
        }
    }

    private void EnqueueDelete()
    {
        if (!_queue.TryEnqueueDelete(new RequestTraceDeleteWriteModel { LogId = _logId }))
        {
            LogDrop("delete");
        }
    }

    private byte[] LimitRawBytes(byte[] bytes)
    {
        return bytes.Length <= _rawCaptureLimit ? bytes : bytes[.._rawCaptureLimit];
    }

    private void LogDrop(string eventName)
    {
        _logger.LogWarning(
            "Request trace queue dropped an outbound WebSocket {EventName} event. logId={logId}, traceId={traceId}, dropped={dropped}, queued={queued}, highWatermark={highWatermark}",
            eventName, _logId, _traceId, _queue.DroppedCount, _queue.QueuedCount, _queue.QueueHighWatermark);
    }
}
