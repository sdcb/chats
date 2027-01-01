using System.Data.Common;
using System.Text;
using Chats;
using Microsoft.Data.Sqlite;
using Npgsql;

sealed class Wizard(MigrateCommand command)
{
    public string Destination { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
        command.DirectoryPath ?? Env("CHATS_DATA") ?? "data"));

    static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

    static string Ask(string question, bool hidden = false)
    {
        Console.Error.Write(question + " ");
        if (!hidden || Console.IsInputRedirected)
            return Console.ReadLine()?.Trim() ?? throw new ImportError("Input ended. For automation use --non-interactive.");
        var input = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.Error.WriteLine(); return input.ToString().Trim(); }
            if (key.Key == ConsoleKey.Escape) throw new ImportError("Cancelled.");
            if (key.Key == ConsoleKey.Backspace) { if (input.Length > 0) input.Length--; }
            else if (!char.IsControl(key.KeyChar)) input.Append(key.KeyChar);
        }
    }

    public DbConnection Source()
    {
        string? file = command.SQLite ?? Env("CHATS_NEW_API_SQLITE");
        string? pg = command.SQLite == null ? Env("CHATS_NEW_API_PG") : null;
        if (file != null && pg != null) throw new ImportError("Set only one of CHATS_NEW_API_SQLITE and CHATS_NEW_API_PG.");
        if (file == null && pg == null)
        {
            if (command.Unattended) throw new ImportError("Set CHATS_NEW_API_PG or CHATS_NEW_API_SQLITE, or pass --sqlite FILE.");
            Console.Error.WriteLine("Import New API into Chats. The source is read-only.");
            switch (Ask("Source [1] PostgreSQL (default)  [2] SQLite:").ToLowerInvariant())
            {
                case "":
                case "1":
                case "postgresql":
                case "postgres":
                    Console.Error.WriteLine("Example: Host=localhost;Port=5432;Database=newapi;Username=newapi;Password=...");
                    pg = Ask("PostgreSQL connection string (hidden):", true);
                    break;
                case "2": case "sqlite": file = Ask("SQLite backup file:").Trim('"'); break;
                default: throw new ImportError("Choose 1 for PostgreSQL or 2 for SQLite.");
            }
        }
        if (file != null)
        {
            if (!File.Exists(file)) throw new ImportError("SQLite backup not found. Supply an existing file.");
            var path = Path.GetFullPath(file);
            if (Path.GetRelativePath(Destination, path).Split(Path.DirectorySeparatorChar)[0] != ".." &&
                !Path.IsPathRooted(Path.GetRelativePath(Destination, path)))
                throw new ImportError("Keep the source file outside the destination.");
            return new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        }
        if (string.IsNullOrWhiteSpace(pg)) throw new ImportError("A PostgreSQL connection string is required.");
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(pg) { Pooling = false };
            if (string.IsNullOrWhiteSpace(settings.Host)) throw new ArgumentException();
            return new NpgsqlConnection(settings.ConnectionString);
        }
        catch (ArgumentException) { throw new ImportError("Invalid PostgreSQL connection string. Use Host=...;Database=...;Username=...;Password=..."); }
    }

    public bool Confirm(Report report)
    {
        Console.Error.WriteLine($"New API → {Destination}");
        Console.Error.WriteLine($"{report.Accounts} users, {report.Keys} keys, {report.Models} models, {report.Channels} channels, {report.Bindings} bindings and site settings.");
        Console.Error.WriteLine($"Opening balance: {report.TotalMicroUnits / 1000000m} {report.Currency}. {report.History.Requests:N0} historical requests, {report.History.Errors:N0} errors included.");
        Console.Error.WriteLine($"Review before going live: {report.RestrictedKeys} restricted keys, {report.DisabledModels} unpriced models disabled, {report.ChannelsForReview} channels disabled for review.");
        foreach (var warning in report.Warnings.Take(12)) Console.Error.WriteLine("  ! " + warning);
        if (report.Warnings.Count > 12) Console.Error.WriteLine($"  ... {report.Warnings.Count - 12} more warnings in the result.");
        bool existing = DestinationStore.Check(Destination);
        if (existing && !command.Overwrite && command.Unattended)
            throw new ImportError("Destination has Chats data. Use --data to select another folder or --overwrite to back up and replace it.");
        if (command.Unattended) return existing;
        if (existing)
        {
            Console.Error.WriteLine("An existing Chats instance will be moved to a separate backup, including its chats and logs.");
            if (Ask("Type OVERWRITE to back up and replace this instance, or press Enter to cancel:") != "OVERWRITE")
                throw new ImportError("Cancelled. Destination unchanged.");
        }
        else if (Ask("Import and verify now? [y/N]").ToLowerInvariant() is not ("y" or "yes" or "是"))
            throw new ImportError("Cancelled. Destination unchanged.");
        return existing;
    }
}
