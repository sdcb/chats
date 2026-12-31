namespace Chats;

sealed class MigrateCommand
{
    public const string Help = """
        chats migrate [--offline] [new-api] [--sqlite FILE] [--data DIR] [--overwrite] [--non-interactive]

        Run chats migrate to import New API users, balances, keys, routes and site settings.
        Choose PostgreSQL or SQLite when prompted. Review once before writing.
        --data DIR           Destination (default: CHATS_DATA or ./data)
        --overwrite          Back up an existing stopped Chats instance before replacing it
        --non-interactive    Never prompt. Supply exactly one source via environment or --sqlite
        --offline            Use a cached or local migration executable only

        Environment: CHATS_NEW_API_PG (Npgsql connection string), CHATS_NEW_API_SQLITE (file),
        CHATS_DATA, CHATS_MIGRATE_NON_INTERACTIVE=1, CHATS_MIGRATE_OVERWRITE=1.
        """;

    public string? SQLite { get; private set; }
    public string? DirectoryPath { get; private set; }
    public bool Overwrite { get; private set; }
    public bool Unattended { get; private set; }
    public bool Offline { get; private set; }

    static bool Flag(string name) => Environment.GetEnvironmentVariable(name)?.Trim().ToLowerInvariant() switch
    {
        null or "" or "0" or "false" => false,
        "1" or "true" => true,
        _ => throw new ArgumentException($"Set {name} to 1 or 0.")
    };

    public static MigrateCommand Parse(string[] args)
    {
        var options = new MigrateCommand
        {
            Overwrite = Flag("CHATS_MIGRATE_OVERWRITE"),
            Unattended = Flag("CHATS_MIGRATE_NON_INTERACTIVE")
        };
        bool named = false;
        for (int i = 0; i < args.Length; i++)
        {
            string Value()
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--"))
                    throw new ArgumentException($"{args[i]} needs a path.");
                return args[++i];
            }
            switch (args[i])
            {
                case "new-api" when !named: named = true; break;
                case "--offline": options.Offline = true; break;
                case "--non-interactive": options.Unattended = true; break;
                case "--overwrite": options.Overwrite = true; break;
                case "--sqlite" when options.SQLite == null: options.SQLite = Value(); break;
                case "--data" when options.DirectoryPath == null: options.DirectoryPath = Value(); break;
                default: throw new ArgumentException("Unknown or duplicate option. Run 'chats migrate' directly. No plan or separate action is needed.");
            }
        }
        return options;
    }
}
