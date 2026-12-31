namespace Chats;

sealed partial class Store
{
    public const int Schema = 4;
    public static string Playground(string path) => Path.Combine(Path.GetDirectoryName(path)!, "chats.db");
    public static void Initialize(string path)
    {
        Operations.EnsureFolder(Path.GetDirectoryName(path)!);
        DatabaseFiles.Resolve(Path.GetDirectoryName(path)!, upgrade: true);
        using var gateway = new Store(path);
        gateway.Migrate(false);
        using var play = new Store(Playground(path));
        play.Migrate(true);
    }

    void Migrate(bool play)
    {
        if (Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='schema_migrations'") == 0
            && Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'") != 0)
            throw new InvalidDataException("Unrecognized database. Choose a fresh CHATS_DATA directory.");
        Run("PRAGMA journal_mode=WAL;");
        Atomic(() =>
        {
            Run("CREATE TABLE IF NOT EXISTS schema_migrations(version INTEGER PRIMARY KEY, installed INTEGER NOT NULL, checksum TEXT)");
            if (Number("SELECT count(*) FROM pragma_table_info('schema_migrations') WHERE name='checksum'") == 0)
                Run("ALTER TABLE schema_migrations ADD COLUMN checksum TEXT");
            int latest = play ? 1 : Schema;
            var version = Number("SELECT coalesce(max(version),0) FROM schema_migrations");
            if (version > latest || version != Number("SELECT count(*) FROM schema_migrations"))
                throw new InvalidDataException("Unsupported schema history.");
            for (int i = 1; i <= latest; i++)
            {
                string resource = $"Chats.Migrations.{(play ? "Play" : "")}{i:D3}.sql";
                using var source = typeof(Store).Assembly.GetManifestResourceStream(resource) ?? throw new InvalidDataException(resource);
                using var reader = new StreamReader(source);
                string sql = reader.ReadToEnd().Replace("\r\n", "\n");
                string digest = Hash(sql);
                if (i <= version)
                {
                    if (i == 1 && !play && version == 1 && Number("SELECT count(*) FROM sqlite_master WHERE name='ledger'") == 1)
                        Run("UPDATE schema_migrations SET checksum=$p0 WHERE version=1 AND checksum IS NULL", digest);
                    if (Number("SELECT count(*) FROM schema_migrations WHERE version=$p0 AND checksum=$p1", i, digest) != 1)
                        throw new InvalidDataException("Migration checksum mismatch: " + resource);
                    continue;
                }
                Run(sql);
                Run("INSERT INTO schema_migrations VALUES($p0,$p1,$p2)", i, Now, digest);
            }
            return true;
        });
    }
    public bool Healthy() => Number("SELECT coalesce(max(version),0) FROM schema_migrations") == Schema;
}
