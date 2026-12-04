using Microsoft.Data.Sqlite;

namespace CritterStack.Persistence;

/// <summary>
/// The SQLite file under the Fisher store, for the one thing the event seam cannot do: give the
/// pages a compaction freed back to the filesystem. Deleting events leaves free pages
/// that SQLite reuses but never returns, so the file stops growing without shrinking until
/// <c>VACUUM</c> rewrites it.
/// </summary>
public static class CritterStackDatabaseFile
{
    /// <summary>The database file, or null when the connection string names none (an in-memory store).</summary>
    public static string? PathOf(string connectionString)
        => new SqliteConnectionStringBuilder(connectionString).DataSource is { Length: > 0 } path && path != ":memory:"
            ? Path.GetFullPath(path)
            : null;

    /// <summary>The file and its <c>-wal</c> sibling, which holds committed pages not yet checkpointed.</summary>
    public static long SizeOf(string connectionString)
        => PathOf(connectionString) is { } path
            ? new[] { path, path + "-wal" }.Where(File.Exists).Sum(x => new FileInfo(x).Length)
            : 0;

    /// <summary>
    /// Checkpoint the WAL and rewrite the file. Needs the file to itself: <c>VACUUM</c> fails while
    /// another connection holds a transaction, which is one reason <c>critterstack db-compact</c> refuses to
    /// run beside a live server.
    /// </summary>
    public static async Task VacuumAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct);

        foreach (var sql in new[] { "PRAGMA wal_checkpoint(TRUNCATE);", "VACUUM;", "PRAGMA wal_checkpoint(TRUNCATE);" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 0;
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}
