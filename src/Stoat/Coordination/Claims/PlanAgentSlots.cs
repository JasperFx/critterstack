using JasperFx.Events;
using Wolverine;

namespace Stoat.Coordination.Claims;

/// <summary>A fresh claim took a slot on a plan with an agent cap (stoat#181).</summary>
public record PlanAgentSlotTaken(string NodeId, string Agent, DateTimeOffset At);

/// <summary>
/// The one stream every fresh claim on a capped plan appends to (stoat#181), which is what makes the cap a guarantee.
/// </summary>
/// <remarks>
/// A claim is a stream per node, so two agents claiming two nodes share no stream: each could count the plan's live claims,
/// see room, and append, and the plan ends up over its cap. Here both also append to <c>slots/{plan}</c>, so the store refuses
/// the second, and its retry (<see cref="ClaimSender"/>) counts again and sees the first. Nothing is read back from this
/// stream: the count is always the plan's live claims, so a slot frees itself when a claim is released or its lease lapses.
/// Fetching the stream costs an uncapped claim nothing it can collide on, since only an append is checked.
/// </remarks>
public class PlanAgentSlots
{
    public string Id { get; set; } = "";

    public int Taken { get; set; }

    public static string KeyFor(string plan) => $"slots/{plan}";

    public void Apply(IEvent<PlanAgentSlotTaken> e)
    {
        Id = e.StreamKey!;
        Taken++;
    }
}

/// <summary>Why a claim was refused: the plan's agent cap is full, and who holds it (stoat#181).</summary>
public record ClaimCapRefusal(int Cap, IReadOnlyList<Plans.AgentCapHolder> Holders)
{
    public string Reason
        => $"this plan runs at most {Cap} agent{(Cap == 1 ? "" : "s")} at a time, and {string.Join(", ", Holders.Select(x => $"{x.Agent} on '{x.Node}'"))} "
           + $"{(Holders.Count == 1 ? "holds" : "hold")} {(Cap == 1 ? "it" : "them")}";
}

/// <summary>Sends a claim, retrying one that lost the race for a capped plan's slots (stoat#181).</summary>
public static class ClaimSender
{
    public static Task<ClaimResult> SendAsync(IMessageBus bus, ClaimNode command, CancellationToken ct)
        => Gates.GateAppendRetry.RunAsync(() => bus.InvokeAsync<ClaimResult>(command, ct), ct);
}
