using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// Issue #10's acceptance criterion, end to end and on the real pieces: a directory that looks like
/// <c>~/.claude</c>, the real file source over it, the real poller, the real store, and the real
/// derivation. Kill an agent mid-wait and critterstack says it stopped and WHY within one sweep, its claim
/// is marked orphaned with that reason, and the tree it held is listed as released.
/// </summary>
public class SessionCoordinationTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("sessions");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private const string Plan =
        """
        schema: 1
        plan: work
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: parser
            kind: issue
            repo: bobcat
            issue: 1
        """;

    private async Task<PlanRegistry> planAsync(CancellationToken ct)
    {
        await _host.Bus.InvokeAsync<PlanCommandResult>(
            new ImportPlan("work", Plan, "test"), ct);

        return await _host.Plans.LoadAsync(ct);
    }

    [Fact]
    public async Task an_agent_killed_mid_wait_leaves_an_explained_claim_and_a_released_tree()
    {
        var ct = TestContext.Current.CancellationToken;

        using var claude = new ClaudeDirectory();
        var worktree = claude.Tree("bobcat", worktree: true);

        // A live agent, mid tool call, holding a worktree.
        claude.Session("s1", 100, worktree, alive: true, status: "busy", name: "bobcat-fix")
            .Transcript("s1", worktree, Transcripts.ToolUse("Bash", DateTimeOffset.UtcNow));

        var poller = new SessionPoller(claude.Source(), _host.Recorder, NullLogger<SessionPoller>.Instance);
        await poller.SweepAsync(ct);

        var registry = await planAsync(ct);

        // It claims a node and, following the skill, names the session it is claiming from.
        var claimed = await _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode("work/parser", "work", "parser", "bobcat-fix", TimeSpan.FromMinutes(30), "s1"), ct);
        claimed.Succeeded.ShouldBeTrue();

        var healthy = AgentRoster.For(registry, await _host.Reader.LoadAsync(ct));
        healthy.Sessions.Single().State.ShouldBe(SessionStates.Running);
        healthy.Sessions.Single().Claims.ShouldHaveSingleItem().Health.ShouldBe(ClaimHealth.Held);
        healthy.Trees.ShouldHaveSingleItem().Owners.ShouldBe(["s1"]);

        // ---- and then somebody stops it, mid-turn ------------------------------------------
        claude.Session("s1", 100, worktree, alive: false, status: "busy", name: "bobcat-fix")
            .Transcript("s1", worktree,
                Transcripts.ToolUse("Bash", DateTimeOffset.UtcNow),
                Transcripts.Interrupted(DateTimeOffset.UtcNow));

        (await poller.SweepAsync(ct)).ShouldBe(1);

        var after = AgentRoster.For(registry, await _host.Reader.LoadAsync(ct));
        var session = after.Sessions.ShouldHaveSingleItem();

        // 1. Stopped, with the cause, within one sweep.
        session.State.ShouldBe(SessionStates.Stopped);
        session.StopCause.ShouldBe(StopCauses.UserInterrupted);

        // 2. The claim is marked orphaned, with the reason.
        var claim = session.Claims.ShouldHaveSingleItem();
        claim.Node.ShouldBe("parser");
        claim.Health.ShouldBe(ClaimHealth.Orphaned);
        claim.Reason.ShouldContain("stopped by a user");

        // 3. The tree it held is released, and it is a worktree still on disk — needs cleanup.
        var tree = after.Trees.ShouldHaveSingleItem();
        tree.Owners.ShouldBeEmpty();
        tree.Released.ShouldBe(["s1"]);
        tree.NeedsCleanup.ShouldBeTrue();
    }

    [Fact]
    public async Task the_node_card_says_the_claim_is_orphaned_without_pretending_it_is_free()
    {
        var ct = TestContext.Current.CancellationToken;

        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("bobcat");

        claude.Session("s1", 100, tree, alive: false, status: "busy")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", DateTimeOffset.UtcNow));

        await new SessionPoller(claude.Source(), _host.Recorder, NullLogger<SessionPoller>.Instance)
            .SweepAsync(ct);

        var registry = await planAsync(ct);
        await _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode("work/parser", "work", "parser", "a", TimeSpan.FromMinutes(30), "s1"), ct);

        var node = PlanStatus.ForAll(registry, await _host.Reader.LoadAsync(ct))["work"]
            .Nodes.Single(x => x.Id == "parser");

        node.ClaimHealth.ShouldBe(ClaimHealth.Orphaned);
        node.ClaimHealthReason.ShouldContain("in flight");
        node.ClaimSession.ShouldBe("s1");

        // Still claimed: the lease is what releases a claim, never critterstack's opinion of the session.
        node.ClaimedBy.ShouldBe("a");
    }

    [Fact]
    public async Task a_session_observation_pulses_the_change_signal_the_awaits_park_on()
    {
        var ct = TestContext.Current.CancellationToken;

        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("bobcat");
        claude.Session("s1", 100, tree, alive: true, status: "busy")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", DateTimeOffset.UtcNow));

        var before = _host.Signal.Changed;

        await new SessionPoller(claude.Source(), _host.Recorder, NullLogger<SessionPoller>.Instance)
            .SweepAsync(ct);

        // The subscription relays through the async daemon, so this is the one place a wait is the
        // mechanism rather than a smell.
        // Generous, because the full suite's load can outlast a short wait; the wait ends at the pulse.
        await CoordinationChangeSignal.WaitAsync(before, TimeSpan.FromSeconds(60), ct);

        _host.Signal.Changed.ShouldNotBe(before);
    }
}
