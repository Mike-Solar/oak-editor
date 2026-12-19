using System.Runtime.InteropServices;

internal sealed partial class WalFixture : IDisposable
{
    private readonly nint connection;

    internal WalFixture(string path)
    {
        if (sqlite3_open(path, out connection) != 0 ||
            sqlite3_exec(connection, "PRAGMA journal_mode=WAL; BEGIN; SELECT count(*) FROM sqlite_master;", 0, 0, 0) != 0)
        {
            Dispose();
            throw new IOException("Cannot hold a WAL reader");
        }
    }

    public void Dispose() => sqlite3_close_v2(connection);

    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_open(string path, out nint db);
    [LibraryImport("sqlite3", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int sqlite3_exec(nint db, string sql, nint callback, nint arg, nint error);
    [LibraryImport("sqlite3")]
    private static partial int sqlite3_close_v2(nint db);
}
