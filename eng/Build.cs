using System.Diagnostics;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Runtime.InteropServices;

string rid = args.Length == 2 ? args[1] : RuntimeInformation.RuntimeIdentifier;
string exe = rid.StartsWith("win-") ? "chats.exe" : "chats";
string dir = $"artifacts/{rid}";
switch (args)
{
    case ["build"]:
        Run("dotnet","build","src/Chats","-c","Release","-p:BuildFrontend=true");
        break;
    case ["publish", _]:
        string toolDir = $"artifacts/migration/{rid}";
        Run("dotnet","publish","src/Chats.Migration","-r",rid,"-c","Release","-o",toolDir);
        var extension = Path.GetExtension(exe);
        string tool = Path.Combine(toolDir, "chats-migrate" + extension);
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tool)));
        File.Copy(tool, $"artifacts/chats-migrate-{rid}{extension}", true);
        Run("dotnet","publish","src/Chats","-r",rid,"-c","Release","-p:BuildFrontend=true","-p:MigrationHash=" + hash,"-o",dir);
        string path = Path.Combine(dir, exe);
        string archive = dir + ".zip";
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
            zip.CreateEntryFromFile(path, exe);
        string asset = $"chats-migrate-{rid}{extension}";
        File.WriteAllText($"artifacts/{rid}.sha256",
            $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive)))}  {rid}.zip\n{hash.ToLowerInvariant()}  {asset}\n");
        Console.WriteLine($"{rid}: {new FileInfo(path).Length} bytes, ZIP {new FileInfo(archive).Length} bytes, web {Directory.GetFiles("src/web/dist","*",SearchOption.AllDirectories).Sum(x => new FileInfo(x).Length)} bytes");
        break;
    case ["test"] or ["test", _]:
        foreach (string test in Directory.GetFiles("tests","*.py").Where(p => Path.GetFileName(p) != "browser.py"))
            Run(OperatingSystem.IsWindows() ? "python" : "python3", test, Path.Combine(dir,exe));
        break;
    default: Console.Error.WriteLine("dotnet eng/Build.cs build | publish <rid> | test [rid]"); return 2;
}
return 0;
static void Run(string file, params string[] args)
{
    var info = new ProcessStartInfo(file);
    foreach (string arg in args) info.ArgumentList.Add(arg);
    using var process = Process.Start(info)!;
    process.WaitForExit();
    if (process.ExitCode != 0) throw new Exception($"{file} failed: {process.ExitCode}");
}
