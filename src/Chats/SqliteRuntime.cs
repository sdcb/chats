using System.Runtime.InteropServices;

namespace Chats;

static class SqliteRuntime
{
    public static void Initialize()
    {
#if STATIC_SQLITE
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
#else
        if (OperatingSystem.IsLinux())
        {
            // Runtime packages include the versioned soname. The unversioned symlink is a development file.
            NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_sqlite3).Assembly,
                (name, _, _) => name == "sqlite3" ? NativeLibrary.Load("libsqlite3.so.0") : IntPtr.Zero);
        }
        SQLitePCL.raw.SetProvider(OperatingSystem.IsWindows()
            ? new SQLitePCL.SQLite3Provider_winsqlite3() : new SQLitePCL.SQLite3Provider_sqlite3());
#endif
    }
}
