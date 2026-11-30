using JasperFx.Events.Vectors;
using Npgsql;

namespace Stoat.Marten.Tests;

/// <summary>
///     Where the Postgres tier's tests get a database, and how they behave when there is not one.
/// </summary>
/// <remarks>
///     ⚠️ <b>Skipped, never silently passed.</b> This tier needs a real PostgreSQL with the
///     <c>vector</c> extension available; a test that quietly did nothing when it was missing would
///     report the tier as working on a machine that has never run it. Every test here asserts the
///     database is reachable first and skips by name otherwise.
/// </remarks>
public static class PostgresFixture
{
    public static string ConnectionString =>
        Environment.GetEnvironmentVariable("stoat_postgres_database")
        ?? "Host=localhost;Port=5432;Database=marten_testing;Username=postgres;password=postgres";

    /// <summary>True when a server is reachable AND pgvector is installable on it.</summary>
    public static async Task<bool> IsAvailableAsync()
    {
        try
        {
            await using var conn = new NpgsqlConnection(ConnectionString);
            await conn.OpenAsync();

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "select count(*) from pg_available_extensions where name = 'vector'";
            var count = (long)(await cmd.ExecuteScalarAsync() ?? 0L);
            return count > 0;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
///     A deterministic embedding provider with three topic axes, so a paraphrase that shares no tokens
///     with the query still lands near it and the vector leg is doing observable work.
/// </summary>
public sealed class TopicEmbeddingProvider: IEmbeddingProvider
{
    private static readonly string[][] topics =
    [
        ["sqlite", "fisher", "file", "embedded"],
        ["postgres", "marten", "pgvector", "relational"],
        ["search", "recall", "retrieval", "lookup", "find"]
    ];

    public int Dimensions => 3;

    public Task<ReadOnlyMemory<float>[]> GenerateEmbeddingsAsync(
        string[] texts, CancellationToken ct = default)
        => Task.FromResult(texts.Select(Embed).ToArray());

    private static ReadOnlyMemory<float> Embed(string text)
    {
        var lower = (text ?? "").ToLowerInvariant();
        var values = new float[3];

        for (var axis = 0; axis < topics.Length; axis++)
        {
            values[axis] = topics[axis].Count(word => lower.Contains(word));
        }

        // A zero vector has no direction, so cosine distance against it is undefined. Bias the axes
        // so every text points somewhere rather than nowhere.
        if (values.All(v => v == 0f)) values[2] = 0.1f;

        return values;
    }
}
