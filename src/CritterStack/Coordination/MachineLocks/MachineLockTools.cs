using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination.MachineLocks;

/// <summary>
/// The machine lock's tools (critterstack#94), twins of the REST routes and <c>critterstack lock</c>: one lock for the box's heavy work,
/// leased, with a reservation, a FIFO queue, and the <c>~/.critter-gate/LOCK</c> file mirrored. They relay through
/// <see cref="MachineLockService"/>, as the routes do.
/// </summary>
[McpServerToolType]
public class MachineLockTools
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string toJson(object value) => JsonSerializer.Serialize(value, jsonOptions);

    /// <summary>How long one parked call waits at most: under a client's tool-call timeout (300s is common), as ask_person's.</summary>
    public const int MaxParkSeconds = 240;

    [McpServerTool(Name = "acquire_machine_lock")]
    [Description(
        "Take the machine lock before heavy work on this box: a whole-solution build, a long test suite, a release. One lock for the " +
        "machine, LEASED (default 30 minutes, max 240): renew it with renew_machine_lock, or with report_activity as the same session " +
        "or agent, and release it with release_machine_lock when done; a lease that runs out frees it on its own. 'reservedFor' lists " +
        "repositories (owner/name) and free tags whose agents may still run heavy work while you hold it. Held by someone else: answers " +
        "'held' with who, or with wait: true joins a first-come queue and parks until it is yours (at most 240s a call; answers 'queued' " +
        "with your place, so call again with wait: true to keep it). A hand-written ~/.critter-gate/LOCK holds the machine until the file " +
        "is gone. While you hold it, ~/.critter-gate/LOCK carries one line saying so.")]
    public static async Task<string> Acquire(
        MachineLockService locks,
        CoordinationChangeSignal signal,
        [Description("Who holds it: your session id ($CLAUDE_CODE_SESSION_ID) or agent name. Release and renew with the same.")] string holder,
        [Description("Why, in a few words: what a person and the other agents read.")] string? reason = null,
        [Description("Repositories (owner/name) and tags whose agents may still run heavy work while you hold it.")] string[]? reservedFor = null,
        [Description("Lease minutes (default 30, max 240).")] double? leaseMinutes = null,
        [Description("Wait for it: join the queue and park until it is yours, or until timeoutSeconds.")] bool wait = false,
        [Description("With wait: seconds to park (default and max 240). Call again on 'queued' to keep your place.")] int timeoutSeconds = MaxParkSeconds,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 1, MaxParkSeconds));
        var command = new AcquireMachineLock(holder, reason, reservedFor, MachineLockEndpoints.Lease(leaseMinutes), wait);

        while (true)
        {
            // Taken BEFORE the attempt, so a release landing between the attempt and the wait still wakes this.
            var changed = signal.Changed;
            var result = await locks.AcquireAsync(command, cancellationToken);
            if (!result.Succeeded || result.Outcome != MachineLockOutcomes.Queued) return answer(result, locks);
            if (DateTimeOffset.UtcNow >= deadline) return answer(result, locks, pending: true);

            var remaining = deadline - DateTimeOffset.UtcNow;
            var tick = remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
            await CoordinationChangeSignal.WaitAsync(changed, tick < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : tick,
                cancellationToken);
        }
    }

    [McpServerTool(Name = "release_machine_lock")]
    [Description(
        "Release the machine lock you hold, as the same holder that took it; the first waiter in the queue may take it next. Called by a " +
        "waiter, it gives up its place. Releasing a lock nobody holds is already true and records nothing.")]
    public static async Task<string> Release(
        MachineLockService locks,
        [Description("The holder that took it.")] string holder,
        CancellationToken cancellationToken = default)
        => answer(await locks.ReleaseAsync(new ReleaseMachineLock(holder), cancellationToken), locks);

    [McpServerTool(Name = "renew_machine_lock")]
    [Description(
        "Renew the machine lock's lease, as its holder: by the lease it was taken with, or by leaseMinutes. A renewal in the first half of " +
        "the lease records nothing, so calling it as a heartbeat is cheap. report_activity renews it too, for a holder that is that " +
        "session or agent.")]
    public static async Task<string> Renew(
        MachineLockService locks,
        [Description("The holder that took it.")] string holder,
        [Description("A new lease, in minutes (max 240); left out, the one it was taken with.")] double? leaseMinutes = null,
        CancellationToken cancellationToken = default)
        => answer(await locks.RenewAsync(new RenewMachineLock([holder], leaseMinutes is > 0 ? TimeSpan.FromMinutes(leaseMinutes.Value) : null),
            cancellationToken), locks);

    [McpServerTool(Name = "machine_lock_status")]
    [Description(
        "The machine lock: free, held (holder, reason, reservation, since, lease expiry) or held outside critterstack by a hand-written " +
        "~/.critter-gate/LOCK (its line), and who is waiting, in order.")]
    public static async Task<string> Status(MachineLockService locks, CancellationToken cancellationToken = default)
        => toJson(await locks.StatusAsync(cancellationToken));

    [McpServerTool(Name = "await_machine_lock")]
    [Description(
        "Block until heavy work is allowed for you, without taking the lock: the machine is free, or you hold the lock, or its holder " +
        "reserved it for your repository or one of your tags (that answers at once). Pass 'repository' and/or 'tag'; 'session' reads the " +
        "repository your declare_agent declared. A hand-written ~/.critter-gate/LOCK blocks everyone until it is gone. Answers 'allowed', " +
        "or 'timeout' with who holds it; call again on a timeout.")]
    public static async Task<string> AwaitHeavyWork(
        MachineLockService locks,
        CoordinationChangeSignal signal,
        IDocumentSessionFactory store,
        [Description("The owner/name repository your heavy work is for.")] string? repository = null,
        [Description("A tag your work carries, which a reservation may name.")] string? tag = null,
        [Description("Your session id: its declared repository counts, and the lock's holder may always go.")] string? session = null,
        [Description("Your agent name, if you might be the lock's holder.")] string? holder = null,
        [Description("Seconds to wait (default and max 240). Call again on a timeout.")] int timeoutSeconds = MaxParkSeconds,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 1, MaxParkSeconds));
        var ask = await AskFor(store, repository, tag, session, holder, cancellationToken);

        while (true)
        {
            var changed = signal.Changed;
            var blocked = await locks.BlocksAsync(ask, cancellationToken);
            if (blocked is null) return toJson(new { outcome = "allowed", machineLock = await locks.StatusAsync(cancellationToken) });
            if (DateTimeOffset.UtcNow >= deadline)
                return toJson(new { outcome = "timeout", waitedSeconds = timeoutSeconds, blockedBy = blocked, machineLock = await locks.StatusAsync(cancellationToken) });

            var remaining = deadline - DateTimeOffset.UtcNow;
            var tick = remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
            await CoordinationChangeSignal.WaitAsync(changed, tick < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : tick,
                cancellationToken);
        }
    }

    /// <summary>Who is asking, for the allow rule: the repository and tag given, a session's declared repository, and the holders a
    /// session or agent name could be.</summary>
    public static async Task<MachineLockAsk> AskFor(IDocumentSessionFactory store, string? repository, string? tag, string? session, string? holder,
        CancellationToken ct)
    {
        var tags = new List<string>();
        if (!string.IsNullOrWhiteSpace(tag)) tags.Add(tag.Trim());

        if (session is { Length: > 0 } && repository is null)
        {
            await using var query = store.QuerySession();
            repository = (await query.LoadAsync<AgentDeclaration>(AgentDeclaration.KeyFor(session), ct))?.Repository;
        }

        // A session id names the holder as surely as an agent name: either may have taken the lock.
        if (holder is null && session is { Length: > 0 }) holder = session;
        else if (session is { Length: > 0 }) tags.Add(session);
        return new MachineLockAsk(holder, null, repository, tags);
    }

    private static string answer(MachineLockResult result, MachineLockService locks, bool pending = false)
    {
        if (!result.Succeeded) return toJson(new { error = "refused", errors = result.Errors });

        var view = MachineLockView.For(result.Lock, result.External ?? locks.Mirror.ExternalHolder(result.Lock), DateTimeOffset.UtcNow, locks.Mirror.FilePath);
        var why = MachineLockEndpoints.Why(result, view);
        if (result.Refused) return toJson(new { error = result.Outcome, errors = new[] { why }, outcome = result.Outcome, machineLock = view });

        return toJson(new
        {
            outcome = result.Outcome,
            recorded = result.Appended,
            position = result.Position,
            pending = pending ? true : (bool?)null,
            said = why,
            machineLock = view
        });
    }
}
