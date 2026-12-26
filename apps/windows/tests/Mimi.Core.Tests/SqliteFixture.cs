using System.Runtime.InteropServices;
using System.Text;

namespace Mimi.Tests;

/// <summary>Writes a small database as another browser would have it (the app itself only reads them). Shared with the UI tests.</summary>
internal static class SqliteFixture
{
    [DllImport("winsqlite3")] private static extern int sqlite3_open_v2(byte[] file, out nint db, int flags, nint vfs);
    [DllImport("winsqlite3")] private static extern int sqlite3_exec(nint db, byte[] sql, nint call, nint data, out nint error);
    [DllImport("winsqlite3")] private static extern int sqlite3_close_v2(nint db);

    public static void Write(string file, string sql)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out var db, 6, 0) != 0) throw new IOException("cannot make " + file);
        try
        {
            if (sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), 0, 0, out var error) != 0) throw new IOException(Marshal.PtrToStringUTF8(error));
        }
        finally
        {
            sqlite3_close_v2(db);
        }
    }

    public const string FirefoxCookies = "CREATE TABLE moz_cookies (id INTEGER PRIMARY KEY, originAttributes TEXT NOT NULL DEFAULT '', name TEXT, value TEXT, host TEXT, path TEXT, expiry INTEGER, isSecure INTEGER, isHttpOnly INTEGER, sameSite INTEGER);";
    public const string FirefoxPages = "CREATE TABLE moz_places (id INTEGER PRIMARY KEY, url TEXT, title TEXT, visit_count INTEGER, hidden INTEGER DEFAULT 0, last_visit_date INTEGER);";
    public const string ChromiumPages = "CREATE TABLE urls (id INTEGER PRIMARY KEY, url TEXT, title TEXT, visit_count INTEGER, hidden INTEGER DEFAULT 0, last_visit_time INTEGER);";
}
