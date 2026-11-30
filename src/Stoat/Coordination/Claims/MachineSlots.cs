using JasperFx.Events;
using Wolverine;

namespace Stoat.Coordination.Claims;

/// <summary>A fresh claim, or a gate run's start, took a slot on the machine (stoat#191, #221).</summary>
public record PlanAgentSlotTaken(string NodeId, string Agent, DateTimeOffset At);

/// <summary>
/// The one stream every claim that needs the machine's word appends to (stoat#191, #221): a claim on a node that uses a machine
/// resource, and every fresh claim while an exclusive node exists. It is what makes those rules a guarantee.
/// </summary>
/// <remarks>
/// A claim is a stream per node, so two agents claiming two nodes share no stream: each could look at the machine, see room, and
/// append. Here both also append to <c>slots/machine</c>, so the store refuses the second, and its retry
/// (<see cref="ClaimSender"/>) looks again and sees the first. Nothing is read back from this stream: what holds the machine is
/// always the live claims and the running gates, so a slot frees itself.
/// </remarks>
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

/// <summary>Sends a claim, retrying one that lost the race for the machine's slots.</summary>
public static class ClaimSender
{
    public static Task<ClaimResult> SendAsync(IMessageBus bus, ClaimNode command, CancellationToken ct)
        => Gates.GateAppendRetry.RunAsync(() => bus.InvokeAsync<ClaimResult>(command, ct), ct);
}
