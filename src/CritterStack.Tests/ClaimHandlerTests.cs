using Fisher;
using Shouldly;
using CritterStack.Coordination.Claims;

namespace CritterStack.Tests;

/// <summary>
/// The leased-claim decisions against the REAL coordination store: commands in through
/// Wolverine, events out to the claim's stream, the snapshot read back through the reader.
/// These are the tests ClaimStoreTests used to be, now proving the store-agnostic handler path
/// end to end rather than an in-memory dictionary.
/// </summary>
public class ClaimHandlerTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("claims");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static string key(string node = "n") => NodeClaim.KeyFor("p", node);

    private Task<ClaimResult> claim(string agent, TimeSpan lease, string node = "n")
        => _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode(key(node), "p", node, agent, lease), TestContext.Current.CancellationToken);

    private async Task<NodeClaim?> find(string node = "n")
        => (await _host.Reader.LoadAsync(TestContext.Current.CancellationToken)).Claims.Find("p", node);

    [Fact]
    public async Task a_claim_lands_as_events_and_reads_back_live()
    {
        var result = await claim("agent-a", TimeSpan.FromMinutes(5));

        result.Succeeded.ShouldBeTrue();
        result.Claim!.Agent.ShouldBe("agent-a");

        var live = await find();
        live.ShouldNotBeNull();
        live.Agent.ShouldBe("agent-a");
        live.Plan.ShouldBe("p");
        live.NodeId.ShouldBe("n");
        live.Released.ShouldBeFalse();

        // And the stream is the record: one NodeClaimed, nothing else.
        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(key(), token: TestContext.Current.CancellationToken);
        events.Select(x => x.Data.GetType()).ShouldBe([typeof(NodeClaimed)]);
    }

    [Fact]
    public async Task claims_conflict_by_holder_and_renew_for_the_same_agent()
    {
        (await claim("agent-a", TimeSpan.FromMinutes(5))).Succeeded.ShouldBeTrue();

        var conflict = await claim("agent-b", TimeSpan.FromMinutes(5));
        conflict.Succeeded.ShouldBeFalse();
        conflict.Conflict!.Agent.ShouldBe("agent-a");

        // Same agent renews rather than conflicts, and keeps the original ClaimedAt.
        var renewed = await claim("agent-a", TimeSpan.FromMinutes(5));
        renewed.Succeeded.ShouldBeTrue();
        renewed.Claim!.ClaimedAt.ShouldBe(conflict.Conflict.ClaimedAt);

        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(key(), token: TestContext.Current.CancellationToken);
        events.Select(x => x.Data.GetType()).ShouldBe([typeof(NodeClaimed), typeof(ClaimRenewed)]);
    }

    [Fact]
    public async Task an_expired_lease_evaporates_which_is_the_whole_point()
    {
        (await claim("crashed-agent", TimeSpan.FromMilliseconds(50))).Succeeded.ShouldBeTrue();

        await Task.Delay(120, TestContext.Current.CancellationToken);

        (await find()).ShouldBeNull();
        (await claim("agent-b", TimeSpan.FromMinutes(5))).Succeeded.ShouldBeTrue();
        (await find())!.Agent.ShouldBe("agent-b");
    }

    [Fact]
    public async Task only_the_holder_reports_or_releases()
    {
        await claim("agent-a", TimeSpan.FromMinutes(5));

        var sneaky = await _host.Bus.InvokeAsync<ReportResult>(
            new ReportNode(key(), "agent-b", "sneaky", TimeSpan.FromMinutes(5)), TestContext.Current.CancellationToken);
        sneaky.Succeeded.ShouldBeFalse();

        var notMine = await _host.Bus.InvokeAsync<ReleaseResult>(
            new ReleaseNode(key(), "agent-b"), TestContext.Current.CancellationToken);
        notMine.Released.ShouldBeFalse();

        var reported = await _host.Bus.InvokeAsync<ReportResult>(
            new ReportNode(key(), "agent-a", "fix is in the parser", TimeSpan.FromMinutes(5)), TestContext.Current.CancellationToken);
        reported.Claim!.Note.ShouldBe("fix is in the parser");
        (await find())!.Note.ShouldBe("fix is in the parser");

        var released = await _host.Bus.InvokeAsync<ReleaseResult>(
            new ReleaseNode(key(), "agent-a"), TestContext.Current.CancellationToken);
        released.Released.ShouldBeTrue();
        (await find()).ShouldBeNull();

        // Released is not gone: the stream keeps the history, and someone else can take it.
        (await claim("agent-b", TimeSpan.FromMinutes(5))).Succeeded.ShouldBeTrue();
        (await find())!.Note.ShouldBeNull();
    }

    [Fact]
    public async Task claims_are_per_node()
    {
        await claim("agent-a", TimeSpan.FromMinutes(5), "one");
        await claim("agent-b", TimeSpan.FromMinutes(5), "two");

        (await find("one"))!.Agent.ShouldBe("agent-a");
        (await find("two"))!.Agent.ShouldBe("agent-b");
    }
}
