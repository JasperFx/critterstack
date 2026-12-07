namespace CritterStack.Coordination.Voice;

/// <summary>A message handed to the page that speaks, numbered so the page asks only for what is new.</summary>
public record BrowserVoiceMessage(long Seq, string Text, string Speaker, string? Voice, bool Urgent, DateTimeOffset At);

/// <summary>
/// Speaking in the browser (critterstack#54): a page a person opted in takes over the voice while it is open, with no command configured, on
/// any operating system. The page holds a lease, renewed while it is open; while it holds one, <see cref="VoiceService"/> hands the queue's
/// messages here instead of to the machine's voice, so the server stays quiet, and the page reads them out. One page at a time: the tabs agree
/// among themselves which one holds it (the page's own code), and the server takes the latest claim. Memory only.
/// </summary>
public sealed class BrowserVoice
{
    /// <summary>How long a claim lasts without a renewal: a closed page gives the voice back within this.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    /// <summary>The most messages kept for the page to read.</summary>
    public const int Kept = 50;

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;
    private readonly LinkedList<BrowserVoiceMessage> _outbox = new();
    private string? _tab;
    private DateTimeOffset _until;
    private long _seq;

    public BrowserVoice(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>The page holding the voice, while its lease holds; null otherwise.</summary>
    public string? Holder
    {
        get
        {
            lock (_gate) return _tab is not null && _until > _clock.GetUtcNow() ? _tab : null;
        }
    }

    /// <summary>Claim or renew the voice for a page.</summary>
    public void Claim(string tab)
    {
        lock (_gate)
        {
            _tab = tab;
            _until = _clock.GetUtcNow() + Lease;
        }
    }

    /// <summary>Give the voice back, when <paramref name="tab"/> holds it (or always, with null).</summary>
    public void Release(string? tab)
    {
        lock (_gate)
        {
            if (tab is null || tab == _tab)
            {
                _tab = null;
                _outbox.Clear();
            }
        }
    }

    public void Hand(VoiceMessage message)
    {
        lock (_gate)
        {
            _outbox.AddLast(new BrowserVoiceMessage(++_seq, message.Spoken, message.Speaker, message.Voice, message.Urgent, message.At));
            while (_outbox.Count > Kept) _outbox.RemoveFirst();
        }
    }

    /// <summary>The messages after <paramref name="after"/>, and the number to ask after next.</summary>
    public (IReadOnlyList<BrowserVoiceMessage> Messages, long Last) After(long after)
    {
        lock (_gate) return (_outbox.Where(x => x.Seq > after).ToList(), _seq);
    }
}
