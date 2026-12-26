using System.Runtime.InteropServices;
using System.Text;

namespace Mimi.Core.Desktop;

/// <summary>
/// Reads another program's SQLite file with the SQLite that Windows has (winsqlite3), so no package is needed for it. The program may
/// have the file open: what is read is a copy, deleted right after.
/// </summary>
public static class SqliteFile
{
    private const string Library = "winsqlite3";
    private const int Row = 100, Done = 101, ReadWrite = 2;

    [DllImport(Library)] private static extern int sqlite3_open_v2(byte[] file, out nint db, int flags, nint vfs);
    [DllImport(Library)] private static extern int sqlite3_close_v2(nint db);
    [DllImport(Library)] private static extern int sqlite3_prepare_v2(nint db, byte[] sql, int bytes, out nint statement, nint tail);
    [DllImport(Library)] private static extern int sqlite3_step(nint statement);
    [DllImport(Library)] private static extern int sqlite3_finalize(nint statement);
    [DllImport(Library)] private static extern int sqlite3_column_count(nint statement);
    [DllImport(Library)] private static extern nint sqlite3_column_text(nint statement, int column);
    [DllImport(Library)] private static extern nint sqlite3_errmsg(nint db);

    /// <summary>The rows of one query, each value as text ("" for NULL).</summary>
    /// <exception cref="IOException">The file is missing, not readable, or not what the query expects.</exception>
    public static List<string[]> Query(string file, string sql)
    {
        var folder = Directory.CreateTempSubdirectory("mimi-read-");
        try
        {
            var copy = Path.Combine(folder.FullName, "copy.db");
            Copy(file, copy);
            // What the program wrote last can still be in the journal beside the file.
            if (File.Exists(file + "-wal")) Copy(file + "-wal", copy + "-wal");
            return Read(copy, sql);
        }
        catch (UnauthorizedAccessException error)
        {
            throw new IOException(error.Message, error);
        }
        finally
        {
            try { folder.Delete(true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Copy(string from, string to)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var target = File.Create(to);
        source.CopyTo(target);
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

    private static List<string[]> Read(string file, string sql)
    {
        nint db = 0, statement = 0;
        try
        {
            // Read and write: the copy's journal is merged into it on opening.
            if (sqlite3_open_v2(Utf8(file), out db, ReadWrite, 0) != 0 || sqlite3_prepare_v2(db, Utf8(sql), -1, out statement, 0) != 0) throw Problem(db);
            var rows = new List<string[]>();
            int step;
            while ((step = sqlite3_step(statement)) == Row)
            {
                var row = new string[sqlite3_column_count(statement)];
                for (var i = 0; i < row.Length; i++) row[i] = Marshal.PtrToStringUTF8(sqlite3_column_text(statement, i)) ?? "";
                rows.Add(row);
            }
            return step == Done ? rows : throw Problem(db);
        }
        finally
        {
            if (statement != 0) sqlite3_finalize(statement);
            if (db != 0) sqlite3_close_v2(db);
        }
    }

    private static IOException Problem(nint db) => new(db == 0 ? "SQLite did not start" : Marshal.PtrToStringUTF8(sqlite3_errmsg(db)));
}
