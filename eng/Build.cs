using System.Diagnostics;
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
        Run("dotnet","publish","src/Chats","-r",rid,"-c","Release","-p:BuildFrontend=true","-o",dir);
        string path = Path.Combine(dir, exe);
        string archive = dir + ".zip";
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
            zip.CreateEntryFromFile(path, exe);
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
