using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Memories;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#139: one node, zoomed in. The detail is one read over what the store already holds (the card's own view, the
/// claim, notes, the Activity, the neighbours across plans), served alike by <c>GET /api/plans/{slug}/nodes/{id}</c>
/// and the <c>get_node</c> MCP tool; GitHub's prose is a separate on-demand read.
/// </summary>
public class NodeDetailTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("node-detail");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private const string Outbox =
        """
        schema: 1
        plan: outbox
        nodes:
          - id: fix
            kind: issue
            repo: JasperFx/wolverine
            issue: 5030
            brief: Send the outbox **inline**.
          - id: green
            kind: test-run-gate
            depends_on: [fix]
          - id: docs
            kind: issue
            repo: JasperFx/wolverine
            depends_on: [fix]
        """;

    private const string Release =
        """
        schema: 1
        plan: release
        nodes:
          - id: ship
            kind: test-run-gate
            depends_on: [outbox/fix]
        """;

    private async Task seed()
    {
        (await send(new ImportPlan("outbox", Outbox, "seed"))).Succeeded.ShouldBeTrue();
        (await send(new ImportPlan("release", Release, "seed"))).Succeeded.ShouldBeTrue();
    }

    private Task<NodeDetailView?> detail(string slug, string id)
        => NodeDetailEndpoints.Detail(slug, id, _host.Plans, _host.Reader, _host.Services.GetRequiredService<IDocumentSessionFactory>(),
            _host.Services.GetRequiredService<PlanRunnerRegistry>(), _host.Memories, ct);

    [Fact]
    public async Task the_detail_is_the_cards_own_view_with_its_neighbours_across_plans()
    {
        await seed();

        var fix = (await detail("outbox", "fix")).ShouldNotBeNull();
        // What /status serves: every plan derived together, so leverage counts the other plan's dependent too.
        var card = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["outbox"].Nodes.Single(x => x.Id == "fix");

        // The zoom never disagrees with the card: it IS the card's view.
        JsonSerializer.Serialize(fix.Node).ShouldBe(JsonSerializer.Serialize(card));
        fix.Brief.ShouldBe("Send the outbox **inline**.");
        fix.Url.ShouldBe("https://github.com/JasperFx/wolverine/issues/5030");
        fix.Repository.ShouldBe("JasperFx/wolverine");
        fix.Node.Unblocks.ShouldBe(3);
        fix.DependsOn.ShouldBeEmpty();
        fix.Unblocks.Select(x => $"{x.Plan}/{x.Id}").ShouldBe(["outbox/green", "outbox/docs", "release/ship"], ignoreOrder: true);

        var ship = (await detail("release", "ship")).ShouldNotBeNull();
        ship.DependsOn.Single().ShouldBe(new NodeNeighbour("outbox", "fix", "fix", "issue", fix.Node.Status, fix.Node.Ready));
        ship.Readiness.ShouldBe("waiting on `outbox/fix`");
        (await detail("outbox", "green"))!.Readiness.ShouldBe("waiting on `fix`");
    }

    [Fact]
    public async Task the_claim_its_questions_the_notes_and_only_this_nodes_activity_come_with_it()
    {
        await seed();
        var key = NodeClaim.KeyFor("outbox", "fix");
        await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(key, "outbox", "fix", "claude", NodeClaim.DefaultLease, "sess-1"), ct);
        await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(key, "claude", "Rebase or merge?", ["rebase", "merge"]), ct);
        await send(new AddPlanNote("outbox", "fix", "Merged by hand in #5044.", null, "jeremy"));
        await send(new AddPlanNote("outbox", "green", "Not this one.", null, "jeremy"));

        var fix = (await detail("outbox", "fix")).ShouldNotBeNull();

        var claim = fix.Claim.ShouldNotBeNull();
        (claim.Agent, claim.Session, claim.Live, claim.Released).ShouldBe(("claude", "sess-1", true, false));
        fix.Questions.Single().Text.ShouldBe("Rebase or merge?");
        fix.Questions.Single().Open.ShouldBeTrue();
        fix.Notes.Select(x => x.Text).ShouldBe(["Merged by hand in #5044."]);
        fix.Readiness.ShouldBe("ready, and claude holds it");

        fix.Timeline.ShouldNotBeEmpty();
        fix.Timeline.ShouldAllBe(x => x.Node == "fix");
        fix.Timeline.ShouldContain(x => x.Source == "claim");
        fix.Timeline.ShouldContain(x => x.Source == "note");
    }

    [Fact]
    public async Task the_recall_is_the_memories_filed_under_the_plan_and_the_nodes_repository()
    {
        await seed();
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new RecordMemory(
            "m-plan", "The outbox plan lands on its integration branch", "Body.", "decision", ["outbox"],
            "plan", "outbox", 1.0, "agent", false, "claude"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new RecordMemory(
            "m-repo", "Wolverine's CI needs the docker compose fleet", "Body.", "reference", [],
            "repository", "JasperFx/wolverine", 1.0, "agent", false, "claude"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new RecordMemory(
            "m-other", "Something about Marten", "Body.", "reference", [],
            "repository", "JasperFx/marten", 1.0, "agent", false, "claude"), ct);

        var fix = (await detail("outbox", "fix")).ShouldNotBeNull();

        fix.Recall.Repository.ShouldBe("JasperFx/wolverine");
        fix.Recall.Memories.Select(x => x.MemoryId).ShouldBe(["m-plan", "m-repo"], ignoreOrder: true);
    }

    [Fact]
    public async Task no_such_plan_or_node_is_a_404()
    {
        await seed();

        (await detail("nowhere", "fix")).ShouldBeNull();
        (await detail("outbox", "ghost")).ShouldBeNull();
    }

    [Fact]
    public async Task a_runners_callouts_about_the_node_ride_along_with_the_resume_line()
    {
        await seed();
        var runners = _host.Services.GetRequiredService<PlanRunnerRegistry>();
        runners.Register(new PlanRunnerRegistration("r1", "outbox", "/src/wolverine", "JasperFx/wolverine", Environment.MachineName, Environment.ProcessId, false));
        var resume = new AgentResume("sess-9", "/src/wolverine-outbox-fix", "cd /src/wolverine-outbox-fix && claude --resume sess-9");
        runners.Report("r1", new PlanRunnerStatus("running", ["fix"], [
            new PlanRunnerCallout("fix", "fix", "CI is red on #5044 and two fix attempts did not clear it", DateTimeOffset.UtcNow, resume),
            new PlanRunnerCallout("go-ahead", "docs", "awaiting a go-ahead", DateTimeOffset.UtcNow),
        ]));

        // A runner reports only while its command stream is open: open it, and take the command waiting on it.
        runners.Enqueue("r1", "pause", null, "jeremy");
        await using var stream = runners.Stream("r1", null, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator();
        (await stream.MoveNextAsync()).ShouldBeTrue();

        var fix = (await detail("outbox", "fix")).ShouldNotBeNull();
        var runner = fix.Runner.ShouldNotBeNull();
        runner.Connected.ShouldBeTrue();
        runner.Running.ShouldBeTrue();
        runner.Callouts.Select(x => x.Kind).ShouldBe(["fix"]);
        runner.Resume.ShouldBe(resume);
    }

    [Fact]
    public async Task get_node_returns_the_same_view_and_names_what_is_missing()
    {
        await seed();
        var services = _host.Services;

        async Task<JsonElement> call(string slug, string id, bool includeGitHub = false)
            => JsonDocument.Parse(await PlanTools.GetNode(_host.Plans, _host.Reader, services.GetRequiredService<IDocumentSessionFactory>(),
                services.GetRequiredService<PlanRunnerRegistry>(), _host.Memories, services.GetRequiredService<NodeGitHubReader>(),
                slug, id, includeGitHub, ct)).RootElement;

        var green = await call("outbox", "green");
        green.GetProperty("node").GetProperty("id").GetString().ShouldBe("green");
        green.GetProperty("readiness").GetString().ShouldBe("waiting on `fix`");

        (await call("nowhere", "fix")).GetProperty("error").GetString()!.ShouldContain("list_plans");
        (await call("outbox", "ghost")).GetProperty("error").GetString()!.ShouldContain("has no node 'ghost'");

        // No token in the test host: the tool says so rather than failing.
        var withText = await call("outbox", "fix", includeGitHub: true);
        withText.GetProperty("detail").GetProperty("node").GetProperty("id").GetString().ShouldBe("fix");
        withText.GetProperty("gitHub").GetProperty("unavailable").GetString().ShouldBe(NodeGitHubReader.NoToken);
        (await call("outbox", "green", includeGitHub: true)).GetProperty("gitHub").GetProperty("unavailable").GetString()!
            .ShouldContain("test-run-gate node has no issue or pull request");
        (await call("outbox", "docs", includeGitHub: true)).GetProperty("gitHub").GetProperty("unavailable").GetString()!
            .ShouldContain("not bound");
    }

    [Theory]
    [InlineData("done", true, null, null, "done")]
    [InlineData("missing", false, null, null, "missing: its reference points at nothing, so the plan needs fixing")]
    [InlineData("running", false, null, null, "running now")]
    [InlineData("open", true, null, null, "ready, awaiting a go-ahead")]
    [InlineData("open", true, "jeremy", null, "ready")]
    [InlineData("claimed", true, "jeremy", "claude", "ready, and claude holds it")]
    public void readiness_says_why_in_the_derivations_order(string status, bool ready, string? approvedBy, string? claimedBy, string expected)
    {
        var view = new NodeStatusView("fix", "issue", "Fix", status, ready, "JasperFx/wolverine#1", null, null, null, null, null, [])
        {
            Plan = "outbox",
            ApprovedForAgents = approvedBy is null ? null : new AgentApproval(approvedBy, DateTimeOffset.UtcNow),
            Approvable = approvedBy is null,
            ClaimedBy = claimedBy,
        };

        NodeDetails.Readiness(view, []).ShouldBe(expected);
    }

    [Fact]
    public void readiness_names_a_held_back_resource_and_a_dependency_that_is_not_loaded()
    {
        var gate = new NodeStatusView("green", "test-run-gate", "Green", "waiting", true, null, null, null, null, null, null, [])
        {
            Plan = "outbox", WaitingOn = ["postgres"],
        };
        NodeDetails.Readiness(gate, []).ShouldBe("ready, held back until postgres has room");

        var borrowing = gate with { Ready = false, DependsOn = ["fix", "elsewhere/publish"] };
        NodeDetails.Readiness(borrowing, [new NodeNeighbour("outbox", "fix", "Fix", "issue", "open", true)])
            .ShouldBe("waiting on `fix`, a node that is not loaded");
    }
}
