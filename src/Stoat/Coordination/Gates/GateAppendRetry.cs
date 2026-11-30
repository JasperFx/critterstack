using JasperFx;
using JasperFx.Events;

namespace Stoat.Coordination.Gates;

/// <summary>
/// Retries an append to a gate's evidence stream that lost a race (stoat#155).
/// </summary>
/// <remarks>
/// <para>
/// <c>critterstack gate run --parallel</c> runs a gate's steps at once, and every step's start and finish is an append
/// to the ONE stream <c>gate/{plan}/{node}</c>. Two steps finishing in the same instant both fetch the stream at
/// version n and both append n+1: the second save is refused as a concurrency conflict (the first start on a new
/// stream races the same way, as a stream-id collision). Before this the route answered 500, and
/// <c>gate exec</c> said the evidence was refused, so a step that passed was never recorded.
/// </para>
/// <para>
/// Each attempt is a whole new handler invocation, so it re-reads the stream and decides again: the start and
/// finish handlers are idempotent on the run id, so a retry after a save that did land appends nothing.
/// Bounded, with a short jittered backoff so the losers do not collide again in lockstep.
/// </para>
/// </remarks>
public static class GateAppendRetry
{
    /// <summary>Attempts in all, the first included.</summary>
    public const int MaxAttempts = 6;

    public static async Task<T> RunAsync<T>(Func<Task<T>> append, CancellationToken ct, int maxAttempts = MaxAttempts,
        Func<int, TimeSpan>? backoff = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await append();
            }
            catch (Exception e) when (attempt < maxAttempts && IsConflict(e))
            {
                await Task.Delay((backoff ?? Backoff)(attempt), ct);
            }
        }
    }

    /// <summary>10–40 ms the first time, growing with each attempt: short, since the winner's save is already done.</summary>
    public static TimeSpan Backoff(int attempt) => TimeSpan.FromMilliseconds(Random.Shared.Next(10, 40) * attempt);

    /// <summary>The store refused the append because the stream moved under it, here or wrapped.</summary>
    public static bool IsConflict(Exception? e) => e switch
    {
        null => false,
        ConcurrencyException or EventStreamUnexpectedMaxEventIdException or ExistingStreamIdCollisionException => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsConflict),
        _ => IsConflict(e.InnerException)
    };
}
