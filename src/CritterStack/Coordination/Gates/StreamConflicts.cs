using JasperFx;
using JasperFx.Events;
using Wolverine.Runtime.Handlers;
using Wolverine.ErrorHandling;

namespace CritterStack.Coordination.Gates;

/// <summary>
/// An append that lost a race on its stream, and the retry that takes it again (critterstack#89, retiring the hand-rolled
/// <c>GateAppendRetry</c> for Wolverine's own error policy).
/// </summary>
/// <remarks>
/// <para>
/// <c>critterstack gate run --parallel</c> runs a gate's steps at once, and every step's start and finish is an append
/// to the ONE stream <c>gate/{plan}/{node}</c>. Two steps finishing in the same instant both fetch the stream at
/// version n and both append n+1: the second save is refused as a concurrency conflict (the first start on a new
/// stream races the same way, as a stream-id collision). Claims race the same way on <c>slots/machine</c>. Before the retry the
/// route answered 500, and <c>gate exec</c> said the evidence was refused, so a step that passed was never recorded.
/// </para>
/// <para>
/// <see cref="Retry"/> is the handlers' policy (<c>GateHandler.Configure</c>, <c>ClaimHandler.Configure</c>): Wolverine retries the
/// invocation inline, each attempt a whole new handler invocation, so it re-reads the stream and decides again. The start and
/// finish handlers are idempotent on the run id, so a retry after a save that did land appends nothing. Bounded, with a short
/// cooldown under full jitter so the losers do not collide again in lockstep; past the last attempt the conflict reaches the
/// endpoint, which answers 409.
/// </para>
/// </remarks>
public static class StreamConflicts
{
    /// <summary>The cooldowns before each retry: short, since the winner's save is already done.</summary>
    public static readonly TimeSpan[] Cooldowns =
        [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(50)];

    /// <summary>Attempts in all, the first included.</summary>
    public static int Attempts => Cooldowns.Length + 1;

    /// <summary>Retry a conflict on the chain's handler inline, with a jittered cooldown between attempts.</summary>
    public static void Retry(HandlerChain chain)
        => chain.OnException(IsConflict, "a lost race on an event stream").RetryWithCooldown(Cooldowns).WithFullJitter();

    /// <summary>The store refused the append because the stream moved under it, here or wrapped.</summary>
    public static bool IsConflict(Exception? e) => e switch
    {
        null => false,
        ConcurrencyException or EventStreamUnexpectedMaxEventIdException or ExistingStreamIdCollisionException => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsConflict),
        _ => IsConflict(e.InnerException)
    };
}
