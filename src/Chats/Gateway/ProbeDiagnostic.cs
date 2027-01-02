using System.Text.Json;

namespace Chats;

// Strings in this record come exclusively from local templates or exact allowlists.
// Never serialize an upstream message, URL, header, request ID or exception text.
record ProbeDiagnostic(string Source, string Kind, string Summary, int? HttpStatus = null,
    string? Code = null, string? ErrorType = null, string? Field = null, int? RetryStatus = null)
{
    public string Serialize() => JsonSerializer.Serialize(this, Wire.Default.ProbeDiagnostic);
    public static ProbeDiagnostic? Parse(string? json) => json == null ? null :
        JsonSerializer.Deserialize(json, Wire.Default.ProbeDiagnostic);

    public static ProbeDiagnostic Local(string source, string summary, int? http = null) =>
        new(source, source is "connection" or "timeout" or "handshake" ? "service" : "unknown", summary, http);

    static string? Value(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    static string? Known(string? value) => value?.ToLowerInvariant() switch
    {
        "unsupported_protocol" or "unsupported_endpoint" or "upstreamllmnotsupported" or "not_implemented" or
        "invalid_request" or "invalid_request_error" or "invalid_parameter" or "invalid_value" or
        "unsupported_parameter" or "missing_required_parameter" or "invalid_type" or "model_not_found" or
        "invalid_api_key" or "authentication_error" or "permission_error" or "insufficient_quota" or
        "rate_limit_error" or "rate_limit_exceeded" or "server_error" or "overloaded_error" => value.ToLowerInvariant(),
        _ => null
    };

    public static ProbeDiagnostic Describe(int? status, JsonElement envelope = default, string source = "http")
    {
        var error = envelope;
        if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("response", out var response)) error = response;
        if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("error", out var inner)
            && inner.ValueKind == JsonValueKind.Object) error = inner;
        string? code = Known(Value(error, "code")), type = Known(Value(error, "type"));
        string message = (Value(error, "message") ?? Value(error, "detail") ?? "").Trim().ToLowerInvariant();
        string? param = Value(error, "param");
        string? field = null;
        string? reason = null;
        foreach (var name in new[] { "messages", "input", "max_tokens", "max_output_tokens", "stream", "stream_options",
                     "tools", "store", "previous_response_id", "content", "context_management" })
        {
            bool missing = message.StartsWith($"field {name} is required", StringComparison.Ordinal) ||
                message.StartsWith($"{name} is required", StringComparison.Ordinal) ||
                message.StartsWith($"missing required parameter: '{name}'", StringComparison.Ordinal);
            if (!missing && param != name) continue;
            if (missing || code == "missing_required_parameter") reason = $"Required field: {name}";
            else if (code is "invalid_parameter" or "unsupported_parameter" or "invalid_type" or "invalid_value")
                reason = $"Rejected parameter: {name}";
            if (reason != null) field = name;
            break;
        }

        bool Has(string value) => code == value || type == value;
        string kind = status switch
        {
            401 or 403 => "auth",
            429 => "rate",
            405 or 501 => "unsupported",
            >= 500 or 408 => "service",
            _ when Has("authentication_error") || Has("invalid_api_key") || Has("permission_error") => "auth",
            _ when Has("rate_limit_exceeded") || Has("rate_limit_error") || Has("insufficient_quota") => "rate",
            _ when (status is null or 400 or 404 or 422) &&
                (Has("unsupported_protocol") || Has("unsupported_endpoint") || Has("upstreamllmnotsupported") || Has("not_implemented")) => "unsupported",
            _ => "unknown"
        };
        string summary = kind switch
        {
            "auth" => "Authentication or permission denied",
            "rate" => "Rate or quota limit reached",
            "service" => "Upstream temporarily unavailable",
            "unsupported" => message.Contains("compactcontext") ? "Context compaction is not supported" : "Operation not supported",
            _ when Has("model_not_found") => "Model not found",
            _ => reason ?? (source == "ws" ? "WebSocket error event" : "Request rejected without a recognized reason")
        };
        return new(source, kind, summary, status, code, type, field);
    }

    public static async Task<ProbeDiagnostic> Read(HttpResponseMessage response, CancellationToken ct)
    {
        int status = (int)response.StatusCode;
        const int limit = 8192;
        if (response.Content.Headers.ContentLength > limit) return Describe(status);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = new byte[limit + 1];
            int length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
            if (length is > 0 and <= limit)
            {
                using var doc = JsonDocument.Parse(bytes.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 16 });
                return Describe(status, doc.RootElement);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException or InvalidOperationException) { }
        return Describe(status);
    }
}
