using System.Net.WebSockets;
using System.Text;

namespace Chats.BE.Services.Models.ChatServices;

/// <summary>
/// Thin abstraction over <see cref="ClientWebSocket"/> so the Responses WebSocket transport can be unit tested.
/// One instance represents one WebSocket connection and can carry multiple response.create turns.
/// </summary>
public interface IResponseWebSocketTransport : IAsyncDisposable
{
    bool IsOpen { get; }

    Task ConnectAsync(Uri uri, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken);

    Task SendTextAsync(string text, CancellationToken cancellationToken);

    /// <summary>Reads one complete text message; returns null when the server closes the connection.</summary>
    Task<string?> ReceiveTextAsync(CancellationToken cancellationToken);
}

public sealed class ClientResponseWebSocketTransport : IResponseWebSocketTransport
{
    private readonly ClientWebSocket _socket = new();

    public bool IsOpen => _socket.State == WebSocketState.Open;

    public Task ConnectAsync(Uri uri, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        foreach (KeyValuePair<string, string> header in headers)
        {
            _socket.Options.SetRequestHeader(header.Key, header.Value);
        }
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        return _socket.ConnectAsync(uri, cancellationToken);
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
    }

    public async Task<string?> ReceiveTextAsync(CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[16 * 1024];
        using MemoryStream ms = new();
        while (true)
        {
            WebSocketReceiveResult result = await _socket.ReceiveAsync(buffer, cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, checked((int)ms.Length));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using CancellationTokenSource cts = new(TimeSpan.FromSeconds(2));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
            }
        }
        catch
        {
            // ignore close errors
        }
        finally
        {
            _socket.Dispose();
        }
    }
}

/// <summary>
/// Per-turn Responses WebSocket state shared between ChatController.ProcessChatSpan and ResponseApiService.
/// Keeps at most one socket open and tracks the last response id so the next tool step can only send
/// new input items with previous_response_id (store=false compatible, connection-local cache).
/// </summary>
public sealed class ResponseWebSocketSession : IAsyncDisposable
{
    private readonly Func<IResponseWebSocketTransport> _transportFactory;
    private IResponseWebSocketTransport? _transport;
    private string? _connectionKey;

    public ResponseWebSocketSession(Func<IResponseWebSocketTransport>? transportFactory = null)
    {
        _transportFactory = transportFactory ?? (() => new ClientResponseWebSocketTransport());
    }

    /// <summary>Response id of the previous completed response on the active connection.</summary>
    public string? PreviousResponseId { get; private set; }

    /// <summary>Number of request.Messages already represented in the active response chain.</summary>
    public int SentMessageCount { get; private set; }

    /// <summary>True after the session failed and fell back to HTTP for the rest of the turn.</summary>
    public bool Disabled { get; private set; }

    /// <summary>True when the most recent GetOrOpenAsync failed while opening the socket.</summary>
    public bool ConnectFailed { get; private set; }

    public bool HasOpenConnection => _transport is { IsOpen: true };

    public bool HasActiveChain => !Disabled && PreviousResponseId != null && HasOpenConnection;

    public async Task<IResponseWebSocketTransport> GetOrOpenAsync(
        string connectionKey,
        Uri uri,
        IReadOnlyDictionary<string, string> headers,
        TimeSpan connectTimeout,
        CancellationToken cancellationToken)
    {
        ConnectFailed = false;
        if (_transport is { IsOpen: true } && string.Equals(_connectionKey, connectionKey, StringComparison.Ordinal))
        {
            return _transport;
        }

        await ResetAsync();
        IResponseWebSocketTransport transport = _transportFactory();
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(connectTimeout);
        try
        {
            await transport.ConnectAsync(uri, headers, timeoutCts.Token);
        }
        catch
        {
            ConnectFailed = true;
            await DisposeTransportQuietlyAsync(transport);
            throw;
        }

        _transport = transport;
        _connectionKey = connectionKey;
        PreviousResponseId = null;
        SentMessageCount = 0;
        return transport;
    }

    public void OnResponseCompleted(string responseId, int sentMessageCount)
    {
        PreviousResponseId = responseId;
        SentMessageCount = sentMessageCount;
    }

    public async Task InvalidateAsync()
    {
        Disabled = true;
        await ResetAsync();
    }

    public ValueTask DisposeAsync() => new(ResetAsync());

    private async Task ResetAsync()
    {
        IResponseWebSocketTransport? transport = _transport;
        _transport = null;
        _connectionKey = null;
        PreviousResponseId = null;
        SentMessageCount = 0;
        if (transport != null)
        {
            await DisposeTransportQuietlyAsync(transport);
        }
    }

    private static async Task DisposeTransportQuietlyAsync(IResponseWebSocketTransport transport)
    {
        try
        {
            await transport.DisposeAsync();
        }
        catch
        {
            // ignore errors while closing/resetting
        }
    }
}
