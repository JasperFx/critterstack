using CritterStack.Coordination.Observations;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// One sweep of the box's Claude Code sessions per interval, handing each observation to the
/// recorder. The fourth poller, and the same shape as the other three — a source seam, an
/// <see cref="IObservationRecorder"/>, and change detection that lives in the recording handler
/// rather than here, so a sweep that sees nothing new appends nothing.
/// </summary>
public sealed class SessionPoller
{
    private readonly IClaudeSessionSource _source;
    private readonly IObservationRecorder _recorder;
    private readonly ILogger<SessionPoller> _logger;

    // What the previous sweep saw, by session id. A session file outlives a killed process, but a graceful exit takes it at once
    // (Claude Code 2.1.314), and a session DISAPPEARING would otherwise stand as "running" forever. One terminal
    // observation closes that, built from the last one we had so the tree it held and the name it went by survive its files.
    private Dictionary<string, AgentSessionObservation> _lastSeen = [];

    // Gone as of the last sweep, closed on this one if still gone. The transcript's last records land around the moment the file
    // goes, and a file being rewritten skips a sweep, so closing at once would judge an exit before its records arrive.
    private Dictionary<string, AgentSessionObservation> _vanishing = [];

    private readonly IObservationReader? _stored;
    private readonly SessionActivityCache? _activity;
    private bool _reconciled;

    /// <param name="activity">Where each sweep leaves the fresh last activity it read, which the recorder ignores as no
    /// news. Absent, it is read and dropped, as before.</param>
    public SessionPoller(IClaudeSessionSource source, IObservationRecorder recorder, ILogger<SessionPoller> logger,
        IObservationReader? stored = null, SessionActivityCache? activity = null)
    {
        _source = source;
        _recorder = recorder;
        _logger = logger;
        _stored = stored;
        _activity = activity;
    }

    /// <summary>Returns how many sessions the sweep found something new about.</summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        IReadOnlyList<AgentSessionObservation> sessions;
        try
        {
            sessions = await _source.ReadAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            // Unlike the wire sources there is no "the source said nothing" observation to record:
            // an unreadable ~/.claude tells us nothing about any particular session, and blanking
            // the roster over it would be the invention this whole design refuses.
            _logger.LogDebug(e, "Claude session sweep failed");
            return 0;
        }

        var changed = 0;
        var seen = new Dictionary<string, AgentSessionObservation>();

        foreach (var read in sessions)
        {
            // What the agent last said (critterstack#66) is memory: kept in the activity cache, and the observation goes on without it.
            if (read.LastSaid is { } said) _activity?.RecordSaid(read.SessionId, said);
            var session = read with { LastSaid = null };
            seen[session.SessionId] = session;

            // A tool call is not news to the store (SameAs ignores activity), but it is to a person asking whether an agent has
            // gone quiet: kept in memory, never appended.
            if (session.LastActivityAt is { } active) _activity?.Record(session.SessionId, active);

            if (await _recorder.RecordAsync(session, ct)) changed++;
        }

        foreach (var (_, last) in _vanishing.Where(x => !seen.ContainsKey(x.Key)))
        {
            if (await close(last, ct)) changed++;
        }

        _vanishing = _lastSeen.Where(x => !seen.ContainsKey(x.Key)).ToDictionary(x => x.Key, x => x.Value);
        _lastSeen = seen;

        return changed + await closeGhostsAsync(seen, ct);
    }

    private Task<bool> close(AgentSessionObservation last, CancellationToken ct)
        => _recorder.RecordAsync(Vanished(last, DateTimeOffset.UtcNow, _source.StopCauseOf(last)), ct);

    /// <summary>
    /// Once, on the first sweep that could read the directory: what the store still has as alive and the disk does not.
    /// <see cref="_lastSeen"/> is this process's memory, so a session that ended while critterstack was down, or across a restart, had nothing
    /// to notice it, and stayed live in the store for good. A declaration is left to its lease, since nothing here ever observed it.
    /// </summary>
    private async Task<int> closeGhostsAsync(IReadOnlyDictionary<string, AgentSessionObservation> seen, CancellationToken ct)
    {
        if (_reconciled || _stored is null) return 0;

        var stores = await _stored.LoadAsync(ct);
        _reconciled = true;

        var changed = 0;
        foreach (var ghost in stores.Sessions.All()
                     .Where(x => x.Provenance == SessionProvenance.Observed && x.State != SessionStates.Stopped && !seen.ContainsKey(x.SessionId)))
        {
            if (await close(ghost, ct)) changed++;
        }

        return changed;
    }

    /// <summary>
    /// The terminal observation for a session whose files went away: everything we last knew about it, now stopped. A cause already
    /// derived stands: a killed session is seen stopped, with its cause, before something cleans its stale file up, and the vanish used
    /// to overwrite that with <c>unknown</c>. Otherwise <paramref name="explained"/>, what its transcript says, and only then
    /// <c>unknown</c>. Keeping the tree and the name matters: a worktree that needed cleaning up must not fall off the board because
    /// the session file it was learned from did.
    /// </summary>
    public static AgentSessionObservation Vanished(AgentSessionObservation last, DateTimeOffset at, string? explained = null)
        => last with
        {
            State = SessionStates.Stopped,
            StopCause = last.StopCause is { } known && known != StopCauses.Unknown ? known : explained ?? StopCauses.Unknown,
            WaitingFor = null,
            SubAgents = [],
            ObservedAt = at
        };
}

/// <summary>Periodic sweeps, default 5s (<c>CritterStack:SessionPollSeconds</c>) — the fastest of the four,
/// because it is a local directory read and because "the agent holding this node died" is the one
/// observation whose value decays by the second.</summary>
public class SessionPollingService : BackgroundService
{
    private readonly SessionPoller _poller;
    private readonly TimeSpan _interval;
    private readonly ILogger<SessionPollingService> _logger;

    public SessionPollingService(SessionPoller poller, IConfiguration configuration, ILogger<SessionPollingService> logger)
    {
        _poller = poller;
        _logger = logger;
        _interval = TimeSpan.FromSeconds(configuration.GetValue("CritterStack:SessionPollSeconds", 5d));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _poller.SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Claude session sweep failed");
            }

            try { await Task.Delay(_interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
