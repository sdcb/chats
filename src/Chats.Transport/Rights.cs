using System.Net.Sockets;
using System.Runtime.InteropServices;

using System.IO.Pipes;
namespace Chats.Transport;

public static unsafe partial class Rights
{
    [StructLayout(LayoutKind.Sequential)]
    struct Vec { public byte* Data; public nuint Length; }
    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public nint Name; public uint Size; public Vec* Vec; public nuint Count; public byte* Control; public nuint Length; public int Flags; }
    [LibraryImport("libc", SetLastError = true)] private static partial nint sendmsg(int fd, Msg* msg, int flags);
    [LibraryImport("libc", SetLastError = true)] private static partial nint recvmsg(int fd, Msg* msg, int flags);
    static int Transfer(PipeStream pipe, Socket? source)
    {
        byte payload = 1;
        Vec vec = new() { Data = &payload, Length = 1 };
        byte* ctrl = stackalloc byte[24];
        new Span<byte>(ctrl, 24).Clear();
        Msg msg = new() { Vec = &vec, Count = 1, Control = ctrl, Length = 24 };
        int fd = (int)pipe.SafePipeHandle.DangerousGetHandle();
        if (source != null)
        {
            *(nuint*)ctrl = 20; *(int*)(ctrl + 8) = 1; *(int*)(ctrl + 12) = 1; *(int*)(ctrl + 16) = (int)source.Handle;
            if (sendmsg(fd, &msg, 0) != 1) throw new IOException("sendmsg " + Marshal.GetLastPInvokeError());
            GC.KeepAlive(source);
        }
        else
        {
            var deadline = Environment.TickCount64 + 10000;
            nint received;
            while ((received = recvmsg(fd, &msg, 0x40000000)) < 0 && Marshal.GetLastPInvokeError() == 11 && Environment.TickCount64 < deadline)
                Thread.Sleep(2);
            if (received != 1 || msg.Length < 20 || *(int*)(ctrl + 8) != 1 || *(int*)(ctrl + 12) != 1)
                throw new IOException("recvmsg " + Marshal.GetLastPInvokeError());
        }
        GC.KeepAlive(pipe);
        return *(int*)(ctrl + 16);
    }

    [LibraryImport("Ws2_32.dll", SetLastError = true)]
    private static partial int WSADuplicateSocketW(SafeSocketHandle socket, uint pid, byte* protocol);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && IntPtr.Size == 8;
    public static void Send(Socket socket, NamedPipeServerStream pipe)
    {
        if (OperatingSystem.IsWindows())
        {
            // Preserve the original handle until the successor acknowledges receipt.
            Span<byte> blob = stackalloc byte[628]; // WSAPROTOCOL_INFOW
            blob.Clear();
            if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) == 0) throw new IOException("Unknown client");
            fixed (byte* ptr = blob)
                if (WSADuplicateSocketW(socket.SafeHandle, pid, ptr) != 0) throw new SocketException();
            pipe.Write(blob);
        }
        else if (Supported) Transfer(pipe, socket);
        else throw new PlatformNotSupportedException();
    }
    public static Socket Receive(NamedPipeClientStream pipe)
    {
        if (OperatingSystem.IsWindows())
        {
            byte[] bytes = new byte[628];
            pipe.ReadExactly(bytes);
            return new Socket(new SocketInformation { ProtocolInformation = bytes, Options = SocketInformationOptions.Listening });
        }
        if (!Supported) throw new PlatformNotSupportedException();
        return new Socket(new SafeSocketHandle(Transfer(pipe, null), ownsHandle: true));
    }
}
