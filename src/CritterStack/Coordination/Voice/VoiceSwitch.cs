namespace CritterStack.Coordination.Voice;

/// <summary>Whether the voice speaks now, as the page and <c>critterstack voice status</c> show it.</summary>
/// <param name="On">A person turned it on (or the server started with it on).</param>
/// <param name="MutedUntil">Muted until then, while on; null when not muted.</param>
/// <param name="Speaking">On, not muted, and a voice is available: what it takes to be heard.</param>
public record VoiceStatus(bool On, DateTimeOffset? MutedUntil, bool Available, string Voice, bool Speaking, int Waiting, string? By, DateTimeOffset? At);

/// <summary>
/// The machine's voice switch (critterstack#53): on or off, and muted until a time. A person's, and only a person's: the page's toggle and
/// <c>critterstack voice</c> go through a route that refuses anything but a person at this machine, and no MCP tool switches it, so an agent
/// can ask to be spoken and never turn the voice on. Memory only: a restart goes back to <see cref="VoiceSettings.Enabled"/>, off by default.
/// </summary>
public sealed class VoiceSwitch
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;
    private bool _on;
    private DateTimeOffset? _mutedUntil;
    private string? _by;
    private DateTimeOffset? _at;

    public VoiceSwitch(VoiceSettings settings, TimeProvider? clock = null)
    {
        _on = settings.Enabled;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>On and not muted now.</summary>
    public bool Speaks
    {
        get
        {
            lock (_gate) return _on && !(_mutedUntil is { } until && until > _clock.GetUtcNow());
        }
    }

    /// <summary>Raised when the voice stops speaking (off or muted), so what was waiting is dropped rather than read out later.</summary>
    public event Action? Silenced;

    public void Turn(bool on, string by)
    {
        lock (_gate)
        {
            _on = on;
            if (!on) _mutedUntil = null;
            (_by, _at) = (by, _clock.GetUtcNow());
        }

        if (!on) Silenced?.Invoke();
    }

    /// <summary>Mute for <paramref name="duration"/>; zero or less unmutes.</summary>
    public void Mute(TimeSpan duration, string by)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            _mutedUntil = duration > TimeSpan.Zero ? now + duration : null;
            (_by, _at) = (by, now);
        }

        if (duration > TimeSpan.Zero) Silenced?.Invoke();
    }

    public VoiceStatus Status(ISpeechSink sink, int waiting)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            var muted = _mutedUntil is { } until && until > now ? _mutedUntil : null;
            return new VoiceStatus(_on, muted, sink.Available, sink.Describe, _on && muted is null && sink.Available, waiting, _by, _at);
        }
    }
}
