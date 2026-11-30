using System.Collections.Concurrent;

namespace Stoat.Coordination.Leads;

/// <summary>
/// Whether a plan's lead is there, read from the lead's own calls (stoat#120): <c>lead_plan</c>, <c>await_questions</c>,
/// <c>answer_question</c>, <c>escalate_question</c> and every relay mark its session as heard from. A lead is alive while it
/// was heard from within <see cref="Window"/>; a lead parked on <c>await_questions</c> calls again well inside it.
/// </summary>
/// <remarks>
/// Memory only, like the CI counts: nothing is appended for a call. After a restart no lead is alive until it calls again,
/// so its questions are a person's meanwhile, which is the safe way round: a lead that cannot be heard from answering is a
/// question nobody answers.
/// </remarks>
public sealed class LeadPresence
{
    /// <summary>How long a lead stays alive after its last call: more than two of <c>await_questions</c>' default parks.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _heard = new(StringComparer.Ordinal);

    /// <summary>The session called at <paramref name="at"/>, which is now for every caller here.</summary>
    public void Heard(string? session, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(session)) return;
        _heard[session.Trim()] = at;
    }

    /// <summary>When the session last called, or null when it has not since this process started.</summary>
    public DateTimeOffset? LastHeard(string session) => _heard.TryGetValue(session, out var at) ? at : null;

    public bool IsAlive(string session, DateTimeOffset now) => LastHeard(session) is { } at && now - at < Window;
}
