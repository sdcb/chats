using System.Diagnostics;

namespace Chats;

static class Services
{
    public static int Manage(string[] args, string data)
    {
        if (args is not ["service", "install" or "start" or "stop" or "status" or "uninstall"])
        {
            Console.Error.WriteLine("chats service install|start|stop|status|uninstall");
            return 2;
        }
        var action = args[1];
        var exe = Environment.ProcessPath!;
        var cwd = Environment.CurrentDirectory;
        if (new[] { exe, data, cwd }.Any(v => v.IndexOfAny(['\n', '\r', '"', '%', '$']) >= 0))
            throw new ArgumentException("Unsupported service path");
        int Run(string file, params string[] options)
        {
            var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in options) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!;
            process.WaitForExit();
            return process.ExitCode;
        }
        if (OperatingSystem.IsWindows())
        {
            var sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            return action switch
            {
                "install" => Run(sc, "create", "Chats", "binPath=", $"\"{exe}\" serve --service-root \"{cwd}\" --data \"{data}\"", "obj=", @"NT AUTHORITY\LocalService", "start=", "auto"),
                "uninstall" => Run(sc, "delete", "Chats"),
                _ => Run(sc, action == "status" ? "query" : action, "Chats")
            };
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var units = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "systemd", "user");
        var unit = Path.Combine(units, "chats.service");
        int Systemctl(params string[] options) => Run("/usr/bin/systemctl", ["--user", .. options]);
        if (action == "install")
        {
            Directory.CreateDirectory(units);
            using (var file = new StreamWriter(new FileStream(unit, FileMode.CreateNew, FileAccess.Write)))
                file.WriteLine($"""
                    [Unit]
                    Description=Chats AI gateway
                    [Service]
                    WorkingDirectory={cwd}
                    ExecStart="{exe}" serve --data "{data}"
                    Restart=on-failure
                    NoNewPrivileges=true
                    UMask=0077
                    TimeoutStopSec=2200
                    [Install]
                    WantedBy=default.target
                    """);
            return Systemctl("daemon-reload") == 0 ? Systemctl("enable", "chats.service") : 1;
        }
        if (action == "uninstall")
        {
            if (!File.Exists(unit) || !File.ReadAllText(unit).Contains("Description=Chats AI gateway")) return 1;
            if (Systemctl("disable", "--now", "chats.service") != 0) return 1;
            File.Delete(unit);
            return Systemctl("daemon-reload");
        }
        return Systemctl(action, "chats.service");
    }
}
