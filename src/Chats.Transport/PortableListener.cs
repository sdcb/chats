using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

using Microsoft.Extensions.Logging;
namespace Chats.Transport;

public sealed class PortableListener(Func<EndPoint, Socket> bind, ILogger<PortableListener> logger) : IConnectionListenerFactory, IConnectionListener
{
    readonly SocketConnectionContextFactory factory = new(new SocketConnectionFactoryOptions(), logger);
    readonly Channel<Socket> queue = Channel.CreateBounded<Socket>(64);
    Socket listener = null!;
    Task loop = Task.CompletedTask;
    volatile bool stop;
    readonly ManualResetEventSlim resume = new(true);
    volatile TaskCompletionSource? parked;
    public async Task Park()
    {
        resume.Reset();
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        parked = signal;
        await signal.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
    public void Resume() { parked = null; resume.Set(); }
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> waiting = new();
    readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Started(string id) => waiting.TryRemove(id, out _);
    public async Task DrainHeaders()
    {
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var end = Environment.TickCount64 + 3000;
        while (!waiting.IsEmpty && Environment.TickCount64 < end) await Task.Delay(5);
        if (!waiting.IsEmpty) Console.Error.WriteLine($"header timeout {waiting.Count}");
    }
    public EndPoint EndPoint { get; private set; } = null!;
    public ValueTask<IConnectionListener> BindAsync(EndPoint ep, CancellationToken ct = default)
    {
        if (listener != null) throw new InvalidOperationException("Only one TCP listener supports takeover.");
        try { listener = bind(ep); }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse) { throw new AddressInUseException(e.Message, e); }
        EndPoint = listener.LocalEndPoint!;
        listener.Listen(512);
        loop = Task.Factory.StartNew(Pump, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return ValueTask.FromResult<IConnectionListener>(this);
    }
    // Do not register the shared listener with this process's IOCP.
    void Pump()
    {
        try
        {
            while (!stop)
            {
                if (parked is { } signal)
                {
                    signal.TrySetResult();
                    resume.Wait();
                    continue;
                }
                if (!listener.Poll(10000, SelectMode.SelectRead) || stop) continue;
                Socket s;
                try { s = listener.Accept(); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { continue; }
                queue.Writer.WriteAsync(s).AsTask().GetAwaiter().GetResult();
            }
        }
        finally { queue.Writer.TryComplete(); }
    }
    public async ValueTask<ConnectionContext?> AcceptAsync(CancellationToken ct = default)
    {
        if (!await queue.Reader.WaitToReadAsync(ct)) { drained.TrySetResult(); return null; }
        var s = await queue.Reader.ReadAsync(ct);
        s.NoDelay = true;
        var c = factory.Create(s);
        var id = c.ConnectionId;
        waiting.TryAdd(id, 0);
        c.ConnectionClosed.Register(() => Started(id));
        return c;
    }
    public Socket Shared => listener;
    public async Task Pause() { stop = true; Resume(); await loop; }
    public async ValueTask UnbindAsync(CancellationToken ct = default) { await Pause(); listener?.Dispose(); }
    public ValueTask DisposeAsync() { resume.Dispose(); factory.Dispose(); return ValueTask.CompletedTask; }
}
