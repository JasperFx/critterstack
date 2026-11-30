using System.Runtime.CompilerServices;

namespace Stoat.Coordination.PlanRunners;

// The plan runner wire (stoat#102). `stoat run-plan <slug> <dir> --watch` registers here, holds a
// command stream open, and reports its state; a person on the plan page starts, pauses, resumes it
// and restarts a node. The runner is always the client. Since stoat#245 a person's Start on the plan
// page may launch one (RunnerStarts); once it registers here it is like any runner from a terminal.
//
// Plain typed JSON, not CloudEvents like the Bobcat runner wire (stoat#77): both ends are Stoat, and
// with no generic CloudEvents mapper resolving a `type` against every handler, there is no "any POST
// invokes any command" hazard for an allowlist to guard.

/// <summary>A resident plan runner says who it is: one process, one plan, one checkout.</summary>
/// <param name="Paused">It started paused (<c>--paused</c>), waiting for a person's start.</param>
/// <param name="ProcessStartedAt">When its process started, so a recycled pid never keeps a dead runner
/// alive (stoat#112). Null from a runner that predates it: the pid alone is checked.</param>
/// <param name="Parallel">Its <c>--parallel</c>: how many agents it runs at once (stoat#176), so a ready node can say it is
/// waiting for a slot. Null from a runner that predates it.</param>
/// <param name="Launcher">Its <c>--launcher</c> and <paramref name="AgentArgs"/> its <c>--agent-args</c> (stoat#245): what the plan page's Start
/// offers for the repository on this machine when a person stored nothing. Null from a runner that predates them.</param>
public record PlanRunnerRegistration(string RunnerId, string Plan, string ProjectDir, string? Repository, string Host, int Pid, bool Paused,
    DateTimeOffset? ProcessStartedAt = null, int? Parallel = null, string? Launcher = null, string? AgentArgs = null);

/// <summary>Who paused a runner and when (stoat#176): what a ready node held by the pause names.</summary>
public record PlanRunnerPause(string By, DateTimeOffset At);

/// <summary>Something waiting on a person that only the runner can see: a give-up, a node that would
/// not land, a limit it stopped at, an issue it may not start without a go-ahead.</summary>
/// <param name="Kind"><c>go-ahead</c>, <c>review</c>, <c>give-up</c>, <c>question</c>, <c>unmergeable</c>, <c>merge</c>, <c>fix</c>
/// (an agent's PR is red or conflicting and the runner could not get it fixed, stoat#129/#132), <c>cloud</c> (a ready node
/// kept for a cloud agent that nothing here will launch, stoat#140), <c>main-red</c> (the default branch is red, so its PRs
/// are held for a fix there, stoat#143), <c>usage-limit</c> (agents stopped by the account's usage limit, resumed at its reset;
/// information, not an ask, stoat#144), <c>drift</c>, <c>limit</c>.</param>
/// <param name="Resume">The way back into the context of the agent that ran this node (stoat#113), or null:
/// a callout about a node no agent of this runner ran (a go-ahead, a limit), or a launcher with no preset
/// session to resume.</param>
/// <param name="Asked">On a <c>question</c> (stoat#115): the agent asked in the agreed form, so the node is
/// held for a person. False: its closing words, shown because its node did not go done.</param>
public record PlanRunnerCallout(string Kind, string? Node, string Detail, DateTimeOffset At, AgentResume? Resume = null, bool Asked = false);

/// <summary>
/// The agent a runner last launched on a node, and how a person gets into its own context (stoat#113):
/// <c>cd &lt;worktree&gt; &amp;&amp; claude --resume &lt;session&gt;</c>. A headless agent can only ask a
/// person in its final message; resuming it is how the person answers where the whole context is, and
/// the runner then judges the node exactly as before, because the worktree and branch are the same.
/// </summary>
public record AgentResume(string Session, string Worktree, string Command);

/// <param name="State"><c>running</c>, <c>paused</c>, <c>waiting</c> (nothing to do yet), <c>limited</c> (no new launches until a
/// usage limit resets, stoat#144) or <c>stopping</c>.</param>
/// <param name="Stale">Re-verifying gates whose pass the integration branch has moved past (stoat#124): the runner owns
/// the branch, so it is the one that can see it. Derived status reads them from a connected runner only.</param>
/// <param name="Base">How the plan's base has moved against its integration branch (stoat#118); null with no integration
/// branch, or before the first check.</param>
/// <param name="Waiting">Ready nodes this runner holds back because a resource they use is full (stoat#101).</param>
/// <param name="Conversations">The agents a person answered through Stoat (stoat#141): the answer, and what the resumed agent
/// is doing with it. Memory only, like the callouts.</param>
/// <param name="Integration">The integration branch this runner owns a worktree for (stoat#156), so a consume node reading
/// that branch can read the pin from the worktree on this machine, where the branch lives before anything is pushed. Null
/// for a plan without one.</param>
/// <param name="Paused">Who paused it and when, while <see cref="State"/> is <c>paused</c> (stoat#176). Null from a runner that
/// predates it; the registry then falls back to the pause command it relayed, or the <c>--paused</c> registration.</param>
/// <param name="Workers">Every agent process it holds, with why it runs and its attempt (stoat#271). Null from a runner that predates it,
/// which only <see cref="Running"/> places.</param>
public record PlanRunnerStatus(string State, IReadOnlyList<string> Running, IReadOnlyList<PlanRunnerCallout> Callouts, string? Detail = null,
    IReadOnlyList<StaleGate>? Stale = null, BaseDrift? Base = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? Waiting = null,
    IReadOnlyList<AgentConversation>? Conversations = null, IntegrationCheckout? Integration = null, PlanRunnerPause? Paused = null,
    IReadOnlyList<LocalPin>? Pins = null, IReadOnlyList<GateProofBehind>? Proofs = null, IReadOnlyList<RunnerWorker>? Workers = null);

/// <summary>How far the branch a done gate releases from has moved past the commit it proved (stoat#228), measured by the runner
/// that has the commit. <see cref="Branch"/> is said as a person reads it (<c>main</c>, not <c>origin/main</c>).</summary>
public record GateProofBehind(string Node, string Commit, string Branch, int Behind);

/// <summary>
/// A consume node's pin as a runner read it from its own checkout's COMMITTED branch (stoat#219): a <c>-local.N</c> pin is never pushed, so
/// GitHub cannot see it, and the runner that committed it can. Never the working copy: an edit nobody committed proves nothing.
/// </summary>
/// <param name="Version">The pinned version, or null when the manifest does not reference the package.</param>
/// <param name="Source">The file it came from, or null when the file is not on the branch.</param>
/// <param name="Checkout">The checkout it was read in, on the runner's host.</param>
public record LocalPin(string Repo, string Package, string? Branch, string? Version, string? Source, string Checkout);

/// <summary>The plan's integration branch and the worktree a runner owns for it (stoat#100, stoat#156).</summary>
public record IntegrationCheckout(string Branch, string Worktree);

/// <summary>
/// A person's answer to an exited agent, and the agent's side since (stoat#141): the runner resumed its session with the
/// answer, in its worktree, under its claim. <see cref="Tail"/> is the end of its log while it runs; <see cref="Reply"/> its
/// final message once it exits.
/// </summary>
public record AgentConversation(string Node, string Question, string Answer, string By, DateTimeOffset At, bool Running,
    string? Tail = null, string? Reply = null, DateTimeOffset? RepliedAt = null);

/// <summary>
/// The plan's base against its integration branch (stoat#118): how many commits it is behind, and the files a merge of the
/// base would conflict in, with the base's commits that touch them. No conflicts and something behind is a decision for a
/// person, said on the panel; conflicts are a <c>drift</c> callout.
/// </summary>
public record BaseDrift(string Base, int Behind, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Commits)
{
    public bool Conflicted => Conflicts.Count > 0;
}

/// <summary>A <c>reverify: on-branch-change</c> gate that passed on <see cref="ProvenAt"/>, while the integration branch's
/// tree is now <see cref="Head"/>'s, a different one (stoat#124).</summary>
public record StaleGate(string Node, string ProvenAt, string Head);

/// <summary>A command to a runner. <see cref="Kind"/> is <c>start</c>, <c>pause</c>, <c>resume</c>, or about a node
/// (<see cref="Node"/>): <c>restart-node</c>, <c>dismiss-question</c>, <c>answer-question</c> with the answer as
/// <see cref="Text"/> (stoat#141).</summary>
public record PlanRunnerCommand(Guid CommandId, string Kind, string? Node, string By, DateTimeOffset At, string? Text = null);

public record PlanRunnerAck(Guid CommandId, bool Accepted, string? Reason = null);

public record PlanRunnerCommandView(Guid CommandId, string Kind, string? Node, string By, DateTimeOffset At, string State, string? Reason,
    string? Text = null);

/// <summary>A runner as the plan page shows it.</summary>
/// <param name="State">What it reported while connected; <c>gone</c> once its process is found dead on this
/// machine, or <c>disconnected</c> once its stream has been closed past <see cref="PlanRunnerRegistry.ReconnectGrace"/>.
/// A runner in either has no <see cref="Running"/> and no <see cref="Callouts"/>: its last report is history,
/// kept in <see cref="Detail"/>, never a current claim (stoat#112).</param>
/// <param name="Connected">Its command stream is open right now: the one sign of life the wire has.</param>
/// <param name="Paused">Who paused it and when, while it is <c>paused</c> (stoat#176).</param>
/// <param name="Parallel">Its <c>--parallel</c>; with <see cref="Running"/> it says how many slots are in use (stoat#176).</param>
/// <param name="Workers">The agents it reported holding (stoat#271): none once it is gone or disconnected, like <see cref="Running"/>; null
/// from a connected runner that predates the field.</param>
public record PlanRunnerView(
    string RunnerId, string Plan, string ProjectDir, string? Repository, string Host, int Pid,
    string State, bool Connected, DateTimeOffset RegisteredAt, DateTimeOffset LastSeenAt,
    IReadOnlyList<string> Running, IReadOnlyList<PlanRunnerCallout> Callouts, string? Detail,
    IReadOnlyList<PlanRunnerCommandView> Commands, BaseDrift? Base = null, IReadOnlyList<AgentConversation>? Conversations = null,
    IntegrationCheckout? Integration = null, PlanRunnerPause? Paused = null, int? Parallel = null, IReadOnlyList<RunnerWorker>? Workers = null);

/// <summary>
/// Is a disconnected runner's process gone (stoat#112)? Only on THIS machine, where its pid means
/// something: a runner on another host is never called gone, only quiet. The same rule as
/// <see cref="Gates.GateRunLiveness"/>, whose probe this shares.
/// </summary>
public static class PlanRunnerLiveness
{
    public static bool IsGone(PlanRunnerRegistration runner, string machine, Func<int, DateTimeOffset?, bool> alive)
        => string.Equals(runner.Host, machine, StringComparison.OrdinalIgnoreCase) && !alive(runner.Pid, runner.ProcessStartedAt);
}

public static class PlanRunnerPauses
{
    /// <summary>Who paused a runner that registered with <c>--paused</c> and has not been started yet.</summary>
    public const string StartedPaused = "run-plan --paused";
}

public static class PlanRunnerCommands
{
    public const string Start = "start";
    public const string Pause = "pause";
    public const string Resume = "resume";
    public const string RestartNode = "restart-node";

    /// <summary>A person answered a node's question, or decided it needs none (stoat#115): launch it again.</summary>
    public const string DismissQuestion = "dismiss-question";

    /// <summary>A person's answer to the question an exited agent left (stoat#141): the runner resumes that agent's session
    /// with it, in its worktree, under its claim.</summary>
    public const string AnswerQuestion = "answer-question";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Start, Pause, Resume, RestartNode, DismissQuestion, AnswerQuestion };

    /// <summary>The commands about one node, which must name one of the plan's.</summary>
    public static readonly IReadOnlySet<string> AboutANode = new HashSet<string> { RestartNode, DismissQuestion, AnswerQuestion };
}

/// <summary>
/// The resident plan runners, in memory (stoat#102), the same choice as the Bobcat runner registry:
/// a runner registers again on every start, so a Stoat restart loses only commands nobody received.
/// An open command stream IS a live runner; there is no lease. A command is pending until the runner
/// acknowledges it, and every stream sends every pending command it has not sent, so a replacement
/// process gets it again; <c>Last-Event-ID</c> keeps a reconnecting stream from repeating itself.
/// </summary>
/// <remarks>
/// Every <c>run-plan --watch</c> mints a new runner id, so a crash or a swap leaves the old entry behind
/// (stoat#112). One that is not connected is judged when it is read: <c>gone</c> at once when its
/// process is dead on this machine, <c>disconnected</c> after <see cref="ReconnectGrace"/>, and dropped
/// when a newer runner for the same plan and checkout on the same host registers, or after
/// <see cref="RetireAfter"/>. An open stream outranks all of it.
/// </remarks>
public sealed class PlanRunnerRegistry
{
    /// <summary>How many settled commands a runner keeps, newest first, for the page to show.</summary>
    public const int CommandHistory = 20;

    /// <summary>A closed stream this recent may be a reconnect in progress (a Stoat restart, a network
    /// blip), not a death: the runner keeps what it last reported.</summary>
    public static readonly TimeSpan ReconnectGrace = TimeSpan.FromSeconds(30);

    /// <summary>A runner not connected for this long is dropped from the registry.</summary>
    public static readonly TimeSpan RetireAfter = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Runner> _runners = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private readonly Func<PlanRunnerRegistration, bool> _gone;

    // The last registration seen per host and repository (stoat#245), kept past a runner's retirement: what Start offers by default.
    private readonly Dictionary<(string Host, string Repository), PlanRunnerRegistration> _lastByRepository = new();
    private long _sequence;

    /// <param name="gone">Is this disconnected runner's process gone? Defaults to
    /// <see cref="PlanRunnerLiveness.IsGone"/> on this machine with the gate-run probe.</param>
    public PlanRunnerRegistry(TimeProvider? time = null, Func<PlanRunnerRegistration, bool>? gone = null)
    {
        _time = time ?? TimeProvider.System;
        _gone = gone ?? (x => PlanRunnerLiveness.IsGone(x, Environment.MachineName, Gates.GateRunLiveness.IsAlive));
    }

    private sealed class Runner(PlanRunnerRegistration registration, DateTimeOffset at)
    {
        public PlanRunnerRegistration Registration { get; set; } = registration;
        public DateTimeOffset RegisteredAt { get; set; } = at;
        public DateTimeOffset LastSeenAt { get; set; } = at;
        public PlanRunnerStatus Status { get; set; } = new(registration.Paused ? "paused" : "running", [], []);
        public int Streams { get; set; }

        /// <summary>When its last stream closed; null while one is open or before the first.</summary>
        public DateTimeOffset? DisconnectedAt { get; set; }
        public List<Command> Commands { get; } = [];
        public TaskCompletionSource Changed { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Command(PlanRunnerCommand wire, long sequence)
    {
        public PlanRunnerCommand Wire { get; } = wire;
        public long Sequence { get; } = sequence;
        public string State { get; set; } = "queued";
        public string? Reason { get; set; }
    }

    /// <summary>Register a runner, or answer the live one a second runner on the same checkout would collide with (stoat#198). Two
    /// runners on one checkout would launch into one working tree, and only <c>ps</c> showed it. A reconnect is the same id, so it is never refused.</summary>
    public PlanRunnerView? Register(PlanRunnerRegistration registration)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (registration.Repository is { Length: > 0 } repository)
                _lastByRepository[(registration.Host.ToLowerInvariant(), repository.ToLowerInvariant())] = registration;

            if (_runners.TryGetValue(registration.RunnerId, out var existing))
            {
                // The same runner again (a reconnect, or Stoat restarted under it): keep its commands.
                existing.Registration = registration;
                existing.LastSeenAt = now;
                existing.Status = existing.Status with { State = registration.Paused ? "paused" : existing.Status.State };
                pulse(existing);
                return null;
            }

            var live = _runners.Values.FirstOrDefault(x => x.Streams > 0 && x.Registration.Plan == registration.Plan
                && string.Equals(x.Registration.Host, registration.Host, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Registration.ProjectDir, registration.ProjectDir, StringComparison.Ordinal));
            if (live is not null) return view(live, now);

            _runners[registration.RunnerId] = new Runner(registration, now);

            // A new runner for the same plan and checkout on the same box replaces any disconnected one.
            foreach (var (id, old) in _runners.ToList())
            {
                if (id != registration.RunnerId && old.Streams == 0
                    && old.Registration.Plan == registration.Plan
                    && string.Equals(old.Registration.Host, registration.Host, StringComparison.OrdinalIgnoreCase)
                    && old.Registration.ProjectDir == registration.ProjectDir)
                {
                    _runners.Remove(id);
                }
            }

            return null;
        }
    }

    /// <summary>The last runner registered for a repository on a host, whatever plan and however long ago (stoat#245), or null.</summary>
    public PlanRunnerRegistration? LastRegistration(string repository, string host)
    {
        lock (_gate)
        {
            return _lastByRepository.GetValueOrDefault((host.ToLowerInvariant(), repository.ToLowerInvariant()));
        }
    }

    public bool Report(string runnerId, PlanRunnerStatus status)
    {
        lock (_gate)
        {
            if (!_runners.TryGetValue(runnerId, out var runner)) return false;
            runner.Status = status;
            runner.LastSeenAt = _time.GetUtcNow();
            return true;
        }
    }

    public bool Exists(string runnerId)
    {
        lock (_gate)
        {
            retire(_time.GetUtcNow());
            return _runners.ContainsKey(runnerId);
        }
    }

    /// <summary>Why a command to this runner could not be delivered, or null when it can: a gone or
    /// disconnected runner would leave it pending forever (stoat#112).</summary>
    public string? Unreachable(string runnerId)
    {
        lock (_gate)
        {
            if (!_runners.TryGetValue(runnerId, out var runner)) return $"no runner '{runnerId}'";

            return liveness(runner, _time.GetUtcNow()) switch
            {
                "gone" => $"runner '{runnerId}' is gone — its process on {runner.Registration.Host} has exited",
                "disconnected" => $"runner '{runnerId}' is disconnected — not seen since {runner.LastSeenAt:u}",
                _ => null
            };
        }
    }

    public string? PlanOf(string runnerId)
    {
        lock (_gate) return _runners.TryGetValue(runnerId, out var runner) ? runner.Registration.Plan : null;
    }

    /// <summary>Queue a command for a runner. Null for a runner that is not registered.</summary>
    public Guid? Enqueue(string runnerId, string kind, string? node, string by, string? text = null)
    {
        lock (_gate)
        {
            if (!_runners.TryGetValue(runnerId, out var runner)) return null;

            var command = new PlanRunnerCommand(Guid.NewGuid(), kind, node, by, _time.GetUtcNow(), text);
            runner.Commands.Add(new Command(command, ++_sequence));
            trim(runner);
            pulse(runner);
            return command.CommandId;
        }
    }

    public bool Acknowledge(string runnerId, PlanRunnerAck ack)
    {
        lock (_gate)
        {
            if (!_runners.TryGetValue(runnerId, out var runner)) return false;
            var command = runner.Commands.FirstOrDefault(x => x.Wire.CommandId == ack.CommandId);
            if (command is null) return false;

            command.State = ack.Accepted ? "accepted" : "refused";
            command.Reason = ack.Reason;
            runner.LastSeenAt = _time.GetUtcNow();
            return true;
        }
    }

    /// <summary>
    /// The runner's command stream: every command not yet acknowledged and not yet sent on this
    /// stream, in order; null at each keep-alive. Ends when the runner is gone or the caller is.
    /// </summary>
    public async IAsyncEnumerable<PlanRunnerCommand?> Stream(
        string runnerId, Guid? lastEventId, TimeSpan keepAlive, [EnumeratorCancellation] CancellationToken ct)
    {
        long sent;
        lock (_gate)
        {
            if (!_runners.TryGetValue(runnerId, out var runner)) yield break;
            runner.Streams++;
            runner.DisconnectedAt = null;
            runner.LastSeenAt = _time.GetUtcNow();
            sent = lastEventId is { } last && runner.Commands.FirstOrDefault(x => x.Wire.CommandId == last) is { } known ? known.Sequence : 0;
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                PlanRunnerCommand? due = null;
                Task changed;
                lock (_gate)
                {
                    if (!_runners.TryGetValue(runnerId, out var runner)) yield break;

                    var next = runner.Commands.FirstOrDefault(x => x.Sequence > sent && x.State is "queued" or "sent");
                    if (next is not null)
                    {
                        next.State = "sent";
                        sent = next.Sequence;
                        due = next.Wire;
                    }

                    changed = runner.Changed.Task;
                }

                if (due is not null)
                {
                    yield return due;
                    continue;
                }

                bool timedOut;
                try
                {
                    await changed.WaitAsync(keepAlive, ct);
                    timedOut = false;
                }
                catch (TimeoutException)
                {
                    timedOut = true;
                }
                catch (OperationCanceledException)
                {
                    yield break;
                }

                if (timedOut) yield return null;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (_runners.TryGetValue(runnerId, out var runner) && --runner.Streams == 0)
                {
                    runner.DisconnectedAt = _time.GetUtcNow();
                    runner.LastSeenAt = runner.DisconnectedAt.Value;
                }
            }
        }
    }

    /// <summary>The stale gates connected runners report, by plan (stoat#124). A disconnected runner's report is history,
    /// like its callouts, and says nothing about the branch now.</summary>
    /// <summary>The nodes connected runners hold back for a full resource, by plan (stoat#101).</summary>
    public IReadOnlyList<(string Plan, string Node, IReadOnlyList<string> Resources)> ResourceWaits()
    {
        lock (_gate)
        {
            return _runners.Values.Where(x => x.Streams > 0)
                .SelectMany(x => (x.Status.Waiting ?? new Dictionary<string, IReadOnlyList<string>>())
                    .Select(w => (x.Registration.Plan, w.Key, w.Value)))
                .ToList();
        }
    }

    /// <summary>How far each done gate's proof is behind its release branch (stoat#228), from connected runners only, like <see cref="StaleGates"/>.</summary>
    public IReadOnlyList<(string Plan, GateProofBehind Proof)> GateProofs()
    {
        lock (_gate)
        {
            return _runners.Values.Where(x => x.Streams > 0)
                .SelectMany(x => (x.Status.Proofs ?? []).Select(proof => (x.Registration.Plan, proof)))
                .ToList();
        }
    }

    public IReadOnlyList<(string Plan, StaleGate Gate)> StaleGates()
    {
        lock (_gate)
        {
            return _runners.Values.Where(x => x.Streams > 0)
                .SelectMany(x => (x.Status.Stale ?? []).Select(gate => (x.Registration.Plan, gate)))
                .ToList();
        }
    }

    /// <summary>The pins connected runners on <paramref name="host"/> read from their committed branches (stoat#219). A path is only an identity on its
    /// own machine, so another host's are never used.</summary>
    public IReadOnlyList<LocalPin> LocalPins(string host)
    {
        lock (_gate)
        {
            return _runners.Values.Where(x => x.Streams > 0 && string.Equals(x.Registration.Host, host, StringComparison.OrdinalIgnoreCase))
                .SelectMany(x => x.Status.Pins ?? [])
                .ToList();
        }
    }

    public IReadOnlyList<PlanRunnerView> All()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            retire(now);
            return _runners.Values.OrderBy(x => x.Registration.Plan, StringComparer.Ordinal).ThenBy(x => x.RegisteredAt)
                .Select(x => view(x, now)).ToList();
        }
    }

    public PlanRunnerView? Find(string runnerId)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            retire(now);
            return _runners.TryGetValue(runnerId, out var runner) ? view(runner, now) : null;
        }
    }

    /// <summary><c>connected</c>; <c>quiet</c>, closed inside the grace and maybe reconnecting (a runner that
    /// registered and has not opened its stream yet is quiet from its registration); <c>gone</c>; or <c>disconnected</c>.</summary>
    private string liveness(Runner runner, DateTimeOffset now)
    {
        if (runner.Streams > 0) return "connected";
        if (_gone(runner.Registration)) return "gone";
        return now - (runner.DisconnectedAt ?? runner.RegisteredAt) <= ReconnectGrace ? "quiet" : "disconnected";
    }

    /// <summary>Drop every runner not connected for <see cref="RetireAfter"/>.</summary>
    private void retire(DateTimeOffset now)
    {
        foreach (var (id, runner) in _runners.ToList())
        {
            if (runner.Streams == 0 && now - (runner.DisconnectedAt ?? runner.LastSeenAt) > RetireAfter) _runners.Remove(id);
        }
    }

    private PlanRunnerView view(Runner runner, DateTimeOffset now)
    {
        var state = liveness(runner, now);
        var current = state is "connected" or "quiet";
        var was = runner.Status.Running is { Count: > 0 } running ? $", was running {string.Join(", ", running)}" : "";

        return new(
            runner.Registration.RunnerId, runner.Registration.Plan, runner.Registration.ProjectDir, runner.Registration.Repository,
            runner.Registration.Host, runner.Registration.Pid,
            current ? runner.Status.State : state, runner.Streams > 0, runner.RegisteredAt, runner.LastSeenAt,
            current ? runner.Status.Running : [],
            current ? runner.Status.Callouts : [],
            current ? runner.Status.Detail : $"{state} — last seen {runner.LastSeenAt:u}{was}",
            runner.Commands.AsEnumerable().Reverse()
                .Select(x => new PlanRunnerCommandView(x.Wire.CommandId, x.Wire.Kind, x.Wire.Node, x.Wire.By, x.Wire.At, x.State, x.Reason, x.Wire.Text))
                .ToList(),
            current ? runner.Status.Base : null,
            current ? runner.Status.Conversations : null,
            current ? runner.Status.Integration : null,
            current && runner.Status.State == "paused" ? pausedBy(runner) : null,
            runner.Registration.Parallel,
            current ? runner.Status.Workers : []);
    }

    /// <summary>
    /// Who paused a paused runner, and when (stoat#176): what it reported, else the last pause it accepted from this registry,
    /// else its <c>--paused</c> registration. A runner from before the field reports none, and a ready node held by its pause
    /// should still be able to say whose it is.
    /// </summary>
    private static PlanRunnerPause pausedBy(Runner runner)
        => runner.Status.Paused
           ?? runner.Commands.Where(x => x.Wire.Kind == PlanRunnerCommands.Pause && x.State == "accepted")
               .OrderByDescending(x => x.Sequence).Select(x => new PlanRunnerPause(x.Wire.By, x.Wire.At)).FirstOrDefault()
           ?? new PlanRunnerPause(PlanRunnerPauses.StartedPaused, runner.RegisteredAt);

    /// <summary>Every runner of each plan (stoat#198): a plan across five repositories has five. Connected first, then newest.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<PlanRunnerView>> AllByPlan()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            retire(now);
            return _runners.Values
                .GroupBy(x => x.Registration.Plan, StringComparer.Ordinal)
                .ToDictionary(g => g.Key,
                    g => (IReadOnlyList<PlanRunnerView>)g.OrderByDescending(x => x.Streams > 0).ThenByDescending(x => x.RegisteredAt).Select(x => view(x, now)).ToList(),
                    StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// The runner each plan's status reads (stoat#176), the one the plan page shows: a connected one first, then the most
    /// recently registered — the same choice as the page's <c>runnerFor</c>. A plan with none registered is absent.
    /// </summary>
    public IReadOnlyDictionary<string, PlanRunnerView> ByPlan()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            retire(now);
            return _runners.Values
                .GroupBy(x => x.Registration.Plan, StringComparer.Ordinal)
                .ToDictionary(g => g.Key,
                    g => view(g.OrderByDescending(x => x.Streams > 0).ThenByDescending(x => x.RegisteredAt).First(), now),
                    StringComparer.Ordinal);
        }
    }

    private static void trim(Runner runner)
    {
        var settled = runner.Commands.Where(x => x.State is "accepted" or "refused").ToList();
        foreach (var old in settled.Take(Math.Max(0, settled.Count - CommandHistory))) runner.Commands.Remove(old);
    }

    private static void pulse(Runner runner)
    {
        var previous = runner.Changed;
        runner.Changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.TrySetResult();
    }
}
