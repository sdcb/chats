using System.Diagnostics;
using System.Security.Cryptography;

namespace Chats;

static class MigrationLauncher
{
    const int Limit = 64 * 1024 * 1024;
    static readonly string Extension = OperatingSystem.IsWindows() ? ".exe" : "";
    static readonly string Name = "chats-migrate" + Extension;

    public static async Task<int> Run(string[] args)
    {
        if (args is [] or ["-h" or "--help"] or ["new-api", "--help"])
        {
            Console.WriteLine("""
                chats migrate [--offline] new-api [--sqlite FILE] ACTION
                  --analyze                Check schema, counts and common blockers
                  --generate-plan FILE     Write a new draft for manual review
                  --dry-run DIR PLAN       Rehearse without writing the destination
                  --apply DIR PLAN         Create a new gateway database
                  --verify DIR PLAN        Compare before first startup
                  --site                   Export homepage JSON
                PostgreSQL reads CHATS_NEW_API_PG. Use a read-only source copy.
                Set CHATS_MIGRATE_PATH to the matching local executable for offline use.
                """);
            return 0;
        }
        bool offline = args is ["--offline", ..];
        if (offline) args = args[1..];
        if (args is not (["new-api", ..] or ["--version"])) return 2;
        try
        {
            string path = await Resolve(offline);
            var info = new ProcessStartInfo(path) { UseShellExecute = false };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException();
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e is InvalidDataException ? e.Message :
                $"Cannot start chats-migrate ({e.GetType().Name}). Check connectivity, permissions or CHATS_MIGRATE_PATH.");
            return 1;
        }
    }

    static void Verify(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > Limit || Convert.ToHexString(SHA256.HashData(file)) != BuildInfo.ToolHash)
            throw new InvalidDataException("Migration tool SHA256 mismatch. Install the matching release asset.");
    }

    static async Task<string> Resolve(bool offline)
    {
        var configured = Environment.GetEnvironmentVariable("CHATS_MIGRATE_PATH");
        if (!string.IsNullOrEmpty(configured))
        {
            if (!Path.IsPathFullyQualified(configured)) throw new InvalidDataException("CHATS_MIGRATE_PATH must be absolute.");
            if (BuildInfo.ToolHash.Length > 0) Verify(configured);
            else
            {
                // Explicitly trusted developer override for unpaired dotnet builds.
                var probe = new ProcessStartInfo(configured, "--version") { RedirectStandardOutput = true, UseShellExecute = false };
                probe.Environment.Remove("CHATS_NEW_API_PG");
                using var child = Process.Start(probe)!;
                var version = await child.StandardOutput.ReadToEndAsync();
                await child.WaitForExitAsync();
                if (child.ExitCode != 0 || version.Trim() != BuildInfo.Version)
                    throw new InvalidDataException("Migration tool version mismatch.");
            }
            return configured;
        }
        if (BuildInfo.ToolHash.Length != 64)
            throw new InvalidDataException("Unpaired build. Set CHATS_MIGRATE_PATH to a trusted local tool.");
        string adjacent = Path.Combine(AppContext.BaseDirectory, Name);
        if (File.Exists(adjacent)) { Verify(adjacent); return adjacent; }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(home)) throw new InvalidDataException("No user profile for migration cache.");
        string dir = Path.Combine(home, ".chats", "tools", BuildInfo.Version, BuildInfo.Rid, BuildInfo.ToolHash);
        string target = Path.Combine(dir, Name);
        if (!File.Exists(target))
        {
            if (offline) throw new InvalidDataException("Offline and no matching cached tool. Set CHATS_MIGRATE_PATH.");
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
            else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var tmp = Path.Combine(dir, Path.GetRandomFileName());
            try
            {
                Console.Error.WriteLine($"Downloading chats-migrate {BuildInfo.Version} ({BuildInfo.Rid}) from GitHub...");
                using var client = new HttpClient { MaxResponseContentBufferSize = Limit, Timeout = TimeSpan.FromMinutes(3) };
                var url = $"https://github.com/sdcb/chats/releases/download/v{BuildInfo.Version}/chats-migrate-{BuildInfo.Rid}{Extension}";
                var bytes = await client.GetByteArrayAsync(url);
                using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write)) output.Write(bytes);
                Verify(tmp);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                try { File.Move(tmp, target); }
                catch (IOException) when (File.Exists(target)) { }
            }
            finally { File.Delete(tmp); }
        }
        Verify(target);
        return target;
    }
}
