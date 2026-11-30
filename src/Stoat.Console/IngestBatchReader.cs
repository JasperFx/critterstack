using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Stoat.Console.Contracts;

namespace Stoat.Console;

/// <summary>
/// What one ingested batch came to: the records this console knows, folded in order, and the ones it
/// skipped, counted by why. <see cref="Unknown"/> is the record kinds (the wire <c>type</c>) this
/// console has no contract for; <see cref="Malformed"/> is records with no object shape, no
/// <c>type</c>, or a body their contract could not read.
/// </summary>
public sealed record IngestedBatch(MonitorEvent[] Events, IReadOnlyList<string> Unknown, int Malformed)
{
    public int Skipped => Unknown.Count + Malformed;
}

/// <summary>
/// Reads <c>POST /api/ingest</c>'s body one record at a time (stoat#157). Binding the whole batch as
/// <c>MonitorEvent[]</c> through STJ's polymorphism rejected the batch when ONE record carried a
/// <c>type</c> this console has no contract for — so a newer Bobcat's additive record kind cost a
/// console every event in the same batch, including the run_started and run_finished around it.
/// A kind this console does not know is skipped and counted, never fatal; the batch is the publisher's
/// fire-and-forget, and the records beside the stranger are still facts about the run.
/// </summary>
public static class IngestBatchReader
{
    private static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web);

    /// <summary>Every wire name this console has a contract for, from the <c>[JsonDerivedType]</c> attributes.</summary>
    public static readonly IReadOnlySet<string> KnownKinds = typeof(MonitorEvent)
        .GetCustomAttributes(typeof(JsonDerivedTypeAttribute), inherit: false)
        .Cast<JsonDerivedTypeAttribute>()
        .Select(a => (string)a.TypeDiscriminator!)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The batch, or null when the body is not a batch at all: not an object, or without an <c>events</c>
    /// array. That is the sender's error and answered 400; everything inside the array is tolerated.
    /// </summary>
    public static IngestedBatch? Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return null;
        if (!tryGetEvents(body, out var events) || events.ValueKind != JsonValueKind.Array) return null;

        var known = new List<MonitorEvent>();
        var unknown = new List<string>();
        var malformed = 0;

        foreach (var record in events.EnumerateArray())
        {
            // A null entry used to reach the registry and answer 500; it says nothing and costs nothing.
            if (record.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;

            if (record.ValueKind != JsonValueKind.Object || !tryGetType(record, out var kind))
            {
                malformed++;
                continue;
            }

            if (!KnownKinds.Contains(kind))
            {
                unknown.Add(kind);
                continue;
            }

            try
            {
                if (record.Deserialize<MonitorEvent>(options) is { } @event) known.Add(@event);
                else malformed++;
            }
            catch (JsonException)
            {
                malformed++;
            }
        }

        return new IngestedBatch(known.ToArray(), unknown, malformed);
    }

    // The publisher writes camelCase; a hand-rolled sender may not. Case-insensitive like the binder was.
    private static bool tryGetEvents(JsonElement body, out JsonElement events)
    {
        foreach (var property in body.EnumerateObject())
        {
            if (property.Name.Equals("events", StringComparison.OrdinalIgnoreCase))
            {
                events = property.Value;
                return true;
            }
        }

        events = default;
        return false;
    }

    private static bool tryGetType(JsonElement record, out string kind)
    {
        foreach (var property in record.EnumerateObject())
        {
            if (property.Name.Equals("type", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
            {
                kind = property.Value.GetString()!;
                return kind.Length > 0;
            }
        }

        kind = "";
        return false;
    }
}

/// <summary>
/// How many records ingestion skipped since this console started, by kind (stoat#157): the count a
/// person asks for when a newer publisher's events are "not showing up". <c>GET /api/ingest/skipped</c>
/// reads it; nothing resets it but a restart.
/// </summary>
public sealed class IngestionSkips
{
    private readonly ConcurrentDictionary<string, long> _unknown = new(StringComparer.Ordinal);
    private long _malformed;

    /// <summary>Counts the batch's skips; returns the kinds seen for the first time, the one warning per kind a log needs.</summary>
    public IReadOnlyList<string> Record(IngestedBatch batch)
    {
        var first = new List<string>();
        foreach (var kind in batch.Unknown)
        {
            if (_unknown.TryAdd(kind, 1)) first.Add(kind);
            else _unknown.AddOrUpdate(kind, 1, (_, n) => n + 1);
        }

        if (batch.Malformed > 0) Interlocked.Add(ref _malformed, batch.Malformed);
        return first;
    }

    /// <summary>Skipped record kinds and how many of each, sorted by kind.</summary>
    public IReadOnlyDictionary<string, long> Unknown => _unknown.OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value);

    public long Malformed => Interlocked.Read(ref _malformed);
}
