using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// Reads another program's SQLite file with the SQLite that comes with Windows (winsqlite3.dll). The file is opened as one
/// that never changes ("immutable"): nothing is written, no lock is taken and no helper file is made next to it, so its
/// owner never notices. If the owner writes at that very moment the read can fail, which is an exception here.
/// </summary>
internal static partial class Sqlite
{
    /// <summary>Every row of the answer, all values as text. Put nothing but numbers of your own into the question.</summary>
    public static List<string?[]> Query(string file, string sql)
    {
        const int readOnly = 0x1, uri = 0x40, row = 100, done = 101;
        var name = "file:" + file.Replace('\\', '/').Replace("%", "%25").Replace("#", "%23").Replace("?", "%3f") + "?mode=ro&immutable=1";
        nint db = 0, statement = 0;
        try
        {
            Check(Open(name, out db, readOnly | uri, 0));
            Check(Prepare(db, sql, -1, out statement, 0));
            var rows = new List<string?[]>();
            int step;
            while ((step = Step(statement)) == row)
            {
                var values = new string?[ColumnCount(statement)];
                for (var i = 0; i < values.Length; i++) values[i] = Marshal.PtrToStringUTF8(ColumnText(statement, i));
                rows.Add(values);
            }
            if (step != done) Check(step);
            return rows;
        }
        finally
        {
            if (statement != 0) Finalize(statement);
            if (db != 0) Close(db);
        }

        static void Check(int result)
        {
            if (result != 0) throw new InvalidDataException($"SQLite {result}");
        }
    }

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_open_v2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string file, out nint db, int flags, nint vfs);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_prepare_v2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Prepare(nint db, string sql, int length, out nint statement, nint tail);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_step")]
    private static partial int Step(nint statement);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_column_count")]
    private static partial int ColumnCount(nint statement);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_column_text")]
    private static partial nint ColumnText(nint statement, int column);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_finalize")]
    private static partial int Finalize(nint statement);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_close_v2")]
    private static partial int Close(nint db);
}
