using Microsoft.Extensions.Configuration;

namespace CritterStack.Coordination.Claims;

/// <summary>
/// How long one <c>ask_person</c> call parks before it answers <c>pending</c>. The 300s workers hit on the critter-stack
/// train was their client's tool timeout, not critterstack's: a call parked for hours was cut off by the client, and the worker went with its
/// recommendation. So each call parks at most this long and says the question is still pending; the worker calls again with the
/// questionId. <c>CritterStack:AskPersonParkSeconds</c>, default 240, under the 300s a client commonly allows.
/// </summary>
public record AskPersonWait(TimeSpan Limit)
{
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(240);

    public static AskPersonWait Default { get; } = new(DefaultLimit);

    public static AskPersonWait From(IConfiguration configuration)
        => int.TryParse(configuration["CritterStack:AskPersonParkSeconds"], out var seconds) && seconds > 0
            ? new AskPersonWait(TimeSpan.FromSeconds(seconds))
            : Default;
}
