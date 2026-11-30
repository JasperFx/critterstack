using JasperFx.Events;
using Wolverine.Persistence.EventSourcing;

namespace Stoat.Coordination.Claims;

/// <summary>A person set how many sessions may work in a repository or on the machine (stoat#197). A null limit clears it.</summary>
public record SessionLimitSet(string Scope, int? Limit, string? Reason, string By, DateTimeOffset At, string? RelayedBy = null) : Plans.IRelayedDecision;

/// <summary>
/// How many sessions may work in one repository, or on this machine, across every plan and runner (stoat#197). Zero is the hold, so stopping work and tuning
/// it are one control. It lives in the store, so it survives a restart and applies to a runner that starts later. It stops new claims; work already running carries on.
/// </summary>
public class SessionLimit
{
    public const string Machine = "machine";

    public string Id { get; set; } = "";

    public string Scope { get; set; } = "";

    public int? Limit { get; set; }

    /// <summary>The limit before a hold, which releasing it restores.</summary>
    public int? Previous { get; set; }

    public string? Reason { get; set; }

    public string By { get; set; } = "";

    /// <summary>The plan lead that relayed the person's word (stoat#244), or null when the person set it.</summary>
    public string? RelayedBy { get; set; }

    public DateTimeOffset At { get; set; }

    public static string KeyFor(string scope) => $"limit/{scope.ToLowerInvariant()}";

    public void Apply(IEvent<SessionLimitSet> e)
    {
        Id = e.StreamKey!;
        if (e.Data.Limit == 0 && Limit is > 0) Previous = Limit;
        Scope = e.Data.Scope;
        Limit = e.Data.Limit;
        Reason = e.Data.Reason;
        By = e.Data.By;
        RelayedBy = e.Data.RelayedBy;
        At = e.Data.At;
    }
}

/// <summary>The point claims under a session limit collide at (stoat#197): the same job <see cref="PlanAgentSlots"/> does for one plan, for the whole machine.</summary>
public class MachineSlots
{
    public const string Key = "slots/machine";

    public string Id { get; set; } = "";

    public int Taken { get; set; }

    public void Apply(IEvent<PlanAgentSlotTaken> e)
    {
        Id = e.StreamKey!;
        Taken++;
    }
}

/// <summary>A session limit and what is using it.</summary>
public record SessionLimitView(string Scope, int Limit, int InUse, string? Reason, string By, DateTimeOffset At, int? Previous)
{
    public bool Full => InUse >= Limit;

    private string Where => Scope == SessionLimit.Machine ? "the machine" : Scope;

    /// <summary>What a held node says.</summary>
    public string Sentence => Limit == 0
        ? $"Held: {Where} is on hold, set by {By}{(Reason is { Length: > 0 } why ? $": {why}" : "")}"
        : $"{Where} {(Full ? "is at its limit of" : "allows")} {Limit} session{(Limit == 1 ? "" : "s")}";
}

/// <summary>The limits in the store, once per load.</summary>
public sealed class SessionLimitCache
{
    private readonly IReadOnlyList<SessionLimit> _limits;

    public SessionLimitCache(IEnumerable<SessionLimit>? limits = null)
        => _limits = (limits ?? []).Where(x => x.Limit is not null).ToList();

    public bool Any => _limits.Count > 0;

    public IReadOnlyList<SessionLimit> All => _limits;
}

public record SetSessionLimit(string Scope, int? Limit, string? Reason, string By, bool Release = false, string? RelayedBy = null)
{
    public string SessionLimitId => SessionLimit.KeyFor(Scope);
}

public record SessionLimitResult(bool Changed, string? Error = null);

public static class SessionLimitHandler
{
    public static SessionLimitResult Handle(SetSessionLimit command, [WriteModel(Required = false)] IEventStream<SessionLimit> stream, DateTimeOffset now)
    {
        if (command.Limit is < 0) return new SessionLimitResult(false, "a session limit can't be negative: 0 is the hold");

        var limit = command.Release ? stream.Aggregate?.Previous : command.Limit;
        if (stream.Aggregate?.Limit == limit && stream.Aggregate?.Reason == command.Reason) return new SessionLimitResult(false);

        stream.AppendOne(new SessionLimitSet(command.Scope, limit, command.Reason, command.By, now, command.RelayedBy));
        return new SessionLimitResult(true);
    }
}
