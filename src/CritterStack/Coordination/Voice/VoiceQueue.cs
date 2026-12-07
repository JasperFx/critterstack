namespace CritterStack.Coordination.Voice;

/// <summary>One thing to say: who says it (an agent's short name) and what.</summary>
public record VoiceMessage(string Speaker, string Text, DateTimeOffset At)
{
    /// <summary>What is read out: "wolverine-gate: the Kafka suite passed".</summary>
    public string Spoken => $"{Speaker}: {Text}";
}

/// <summary>Why a message was not queued, or null when it was.</summary>
public static class VoiceRefusals
{
    public const string Empty = "nothing to say";
    public const string Repeated = "already waiting to be said";
    public const string TooSoon = "this agent spoke a moment ago";
}

/// <summary>
/// The machine's one voice queue (critterstack#53): every agent's spoken report waits here and is read out one at a time, so several agents
/// never talk over one another. Its rules, each refusing a specific wrong answer: a message that waited past <see cref="VoiceSettings.MaxWait"/>
/// is dropped rather than read out as a backlog; one repeated while it waits is collapsed into the one waiting; a long one is cut at
/// <see cref="VoiceSettings.MaxLength"/>; and an agent is heard at most once per <see cref="VoiceSettings.PerAgent"/>. Memory only, like the
/// rest of the voice: a restart forgets what was waiting.
/// </summary>
public sealed class VoiceQueue
{
    private readonly Lock _gate = new();
    private readonly LinkedList<VoiceMessage> _waiting = new();
    private readonly Dictionary<string, DateTimeOffset> _lastBySpeaker = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _clock;
    private TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public VoiceQueue(VoiceSettings settings, TimeProvider? clock = null)
    {
        Settings = settings;
        _clock = clock ?? TimeProvider.System;
    }

    public VoiceSettings Settings { get; }

    /// <summary>How many messages are waiting.</summary>
    public int Count
    {
        get { lock (_gate) return _waiting.Count; }
    }

    /// <summary>Completes when a message arrives; take a fresh one after each wait.</summary>
    public Task Arrived
    {
        get { lock (_gate) return _arrived.Task; }
    }

    /// <summary>Queue a message, or say why not.</summary>
    public string? Offer(string speaker, string text)
    {
        var said = Shorten(text, Settings.MaxLength);
        if (said.Length == 0) return VoiceRefusals.Empty;

        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            var who = string.IsNullOrWhiteSpace(speaker) ? "an agent" : speaker.Trim();
            if (_waiting.Any(x => string.Equals(x.Speaker, who, StringComparison.OrdinalIgnoreCase) && x.Text == said)) return VoiceRefusals.Repeated;
            if (_lastBySpeaker.TryGetValue(who, out var last) && now - last < Settings.PerAgent) return VoiceRefusals.TooSoon;

            _lastBySpeaker[who] = now;
            _waiting.AddLast(new VoiceMessage(who, said, now));
            _arrived.TrySetResult();
            _arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return null;
        }
    }

    /// <summary>The next message to say, dropping every one that waited too long; null when nothing is left.</summary>
    public VoiceMessage? Next()
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            while (_waiting.First is { } first)
            {
                _waiting.RemoveFirst();
                if (now - first.Value.At <= Settings.MaxWait) return first.Value;
            }

            return null;
        }
    }

    /// <summary>Forget everything waiting: the voice was turned off or muted, and a backlog must never play when it comes back.</summary>
    public void Clear()
    {
        lock (_gate) _waiting.Clear();
    }

    /// <summary>The text cut to <paramref name="max"/> characters at a word, with an ellipsis, and its whitespace collapsed.</summary>
    public static string Shorten(string? text, int max)
    {
        var plain = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (plain.Length <= max) return plain;
        var cut = plain.LastIndexOf(' ', max - 1);
        return $"{plain[..(cut > max / 2 ? cut : max - 1)]}…";
    }

    /// <summary>An agent's short name to say before its message: its session's title, its first few words.</summary>
    public static string ShortName(string? name)
    {
        var words = (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "an agent";
        var said = string.Join(' ', words.Take(3));
        return said.Length > 28 ? said[..28].TrimEnd() : said;
    }
}
