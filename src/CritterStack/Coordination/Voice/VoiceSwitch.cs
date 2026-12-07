namespace CritterStack.Coordination.Voice;

/// <summary>Whether the voice speaks now, as the page and <c>critterstack voice status</c> show it.</summary>
/// <param name="On">A person turned it on (or the server started with it on).</param>
/// <param name="MutedUntil">Muted until then, while on; null when not muted.</param>
/// <param name="Speaking">On, not muted, and a voice is available: what it takes to be heard.</param>
public record VoiceStatus(bool On, DateTimeOffset? MutedUntil, bool Available, string Voice, bool Speaking, int Waiting, string? By, DateTimeOffset? At)
{
    /// <summary>The supervisor events said aloud, by kind (critterstack#54); empty: only what agents ask.</summary>
    public IReadOnlyList<string> Events { get; init; } = [];

    /// <summary>A page holds the voice and speaks in the browser (critterstack#54).</summary>
    public bool InBrowser { get; init; }

    /// <summary>The voices agents are given, one each (critterstack#54); empty: one voice for all.</summary>
    public IReadOnlyList<string> Voices { get; init; } = [];

    /// <summary>"22:00-07:00", or null; and whether it is quiet now.</summary>
    public string? QuietHours { get; init; }
    public bool Quiet { get; init; }
}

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
    private IReadOnlyList<string> _events;

    public VoiceSwitch(VoiceSettings settings, TimeProvider? clock = null)
    {
        _on = settings.Enabled;
        _events = settings.Events;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The supervisor event kinds said aloud now (critterstack#54): the settings' at start, a person's since.</summary>
    public IReadOnlyList<string> Events
    {
        get { lock (_gate) return _events; }
    }

    /// <summary>A person picks which kinds of event are said aloud; anything not a <see cref="VoiceEvents"/> kind is ignored.</summary>
    public void SayEvents(IEnumerable<string> kinds, string by)
    {
        var known = VoiceEvents.Kinds.Where(kinds.Contains).ToList();
        lock (_gate)
        {
            _events = known;
            (_by, _at) = (by, _clock.GetUtcNow());
        }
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

    public VoiceStatus Status(ISpeechSink sink, int waiting, BrowserVoice? browser = null, VoiceSettings? settings = null)
    {
        var now = _clock.GetUtcNow();
        var inBrowser = browser?.Holder is not null;
        var quiet = settings?.QuietHours is not null && settings.IsQuiet(TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, _clock.LocalTimeZone).DateTime));
        lock (_gate)
        {
            var muted = _mutedUntil is { } until && until > now ? _mutedUntil : null;
            return new VoiceStatus(_on, muted, sink.Available || inBrowser, inBrowser ? "this browser" : sink.Describe,
                _on && muted is null && (sink.Available || inBrowser) && !quiet, waiting, _by, _at)
            {
                Events = _events,
                InBrowser = inBrowser,
                Voices = settings?.Voices ?? [],
                QuietHours = settings?.QuietHours is { } hours ? $"{hours.From.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)}-{hours.To.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)}" : null,
                Quiet = quiet
            };
        }
    }
}
