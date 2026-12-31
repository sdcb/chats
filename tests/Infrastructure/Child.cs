using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Fixtures;

public record Output(int ExitCode, string Stdout, string Stderr);
public sealed class Child : IDisposable
{
    readonly Process process;
    public readonly ConcurrentQueue<string> Lines = new();
    readonly ConcurrentQueue<string> errors = new();
    public Child(ProcessStartInfo info)
    {
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardOutputEncoding = info.StandardErrorEncoding = Encoding.UTF8;
        info.UseShellExecute = false;
        process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) Lines.Enqueue(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) errors.Enqueue(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }
    public bool Exited => process.HasExited;
    public void Input(string text)
    {
        process.StandardInput.WriteLine(text);
        process.StandardInput.Close();
    }
    public Output Finish(int seconds = 25)
    {
        if (!process.WaitForExit(seconds * 1000)) throw new TimeoutException("CLI timed out");
        process.WaitForExit();
        return new(process.ExitCode, string.Join('\n', Lines), string.Join('\n', errors));
    }
    public void Dispose()
    {
        if (!process.HasExited) process.Kill(true);
        process.WaitForExit();
        process.Dispose();
    }
}
