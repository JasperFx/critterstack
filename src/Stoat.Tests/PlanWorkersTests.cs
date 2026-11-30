using Microsoft.Extensions.DependencyInjection;
using JasperFx.Events.Documents;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#178 in the store: what a plan's workers start with (its <c>model:</c> and lean <c>skills:</c>, a node's own
/// <c>model:</c>), and what they cost, recorded per attempt and totalled on the plan's status.
/// </summary>
public class PlanWorkersTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("workers");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private const string Document =
        """
        schema: 1
        plan: ui
        model: claude-sonnet-5-5
        skills: [wolverine-handlers-fundamentals]
        nodes:
          - id: hard
            kind: test-run-gate
            model: claude-opus-5-5
          - id: easy
            kind: test-run-gate
        """;

    private async Task<PlanDocument> document() => (await _host.Plans.LoadAsync(ct)).Find("ui")!.Document!;

    [Fact]
    public async Task a_plan_says_what_its_workers_start_with_and_a_node_can_ask_for_a_bigger_model()
    {
        (await send(new ImportPlan("ui", Document, "seed"))).Succeeded.ShouldBeTrue();

        var plan = await document();
        plan.Model.ShouldBe("claude-sonnet-5-5");
        plan.Skills.ShouldBe(["wolverine-handlers-fundamentals"]);
        plan.FindNode("hard")!.Model.ShouldBe("claude-opus-5-5");
        plan.FindNode("easy")!.Model.ShouldBeNull();

        // And what the runner reads, the plan detail, carries all three.
        var detail = PlanViews.Detail((await _host.Plans.LoadAsync(ct)).Find("ui")!);
        detail.Model.ShouldBe("claude-sonnet-5-5");
        detail.Skills.ShouldBe(["wolverine-handlers-fundamentals"]);
        detail.Nodes!.Single(x => x.Id == "hard").Model.ShouldBe("claude-opus-5-5");
    }

    [Fact]
    public async Task change_plan_sets_and_clears_the_workers_model_and_leaves_the_header_alone()
    {
        (await send(new ImportPlan("ui", Document, "seed"))).Succeeded.ShouldBeTrue();

        (await send(new ChangePlanHeader("ui", null, null, null, "jeremy", Model: "claude-opus-5-5"))).EventsAppended.ShouldBe(1);
        (await document()).Model.ShouldBe("claude-opus-5-5");
        (await document()).Skills.ShouldBe(["wolverine-handlers-fundamentals"], "skills left out are unchanged");

        (await send(new ChangePlanHeader("ui", null, null, null, "jeremy", Model: "", Skills: []))).EventsAppended.ShouldBe(1);
        (await document()).Model.ShouldBeNull();
        (await document()).Skills.ShouldBeEmpty();

        (await send(new ChangePlanHeader("ui", null, null, null, "jeremy", Model: ""))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public void a_model_on_a_node_the_runner_never_launches_or_a_model_that_is_not_one_word_is_refused()
    {
        PlanParser.Parse(Document.Replace("  - id: easy\n    kind: test-run-gate", "  - id: easy\n    kind: publish\n    package: X\n    model: claude-opus-5-5"))
            .Errors.ShouldContain(x => x.Contains("'model' is for the nodes the plan runner launches"));
        PlanParser.Parse(Document.Replace("model: claude-opus-5-5", "model: claude opus")).Errors
            .ShouldContain(x => x.Contains("not one word"));
        PlanParser.Parse(Document.Replace("[wolverine-handlers-fundamentals]", "[../../etc]")).Errors
            .ShouldContain(x => x.Contains("is not a skill's name"));
    }

    [Fact]
    public async Task what_each_attempt_cost_is_kept_on_its_node_and_totalled_on_the_plan()
    {
        (await send(new ImportPlan("ui", Document, "seed"))).Succeeded.ShouldBeTrue();
        var key = NodeClaim.KeyFor("ui", "hard");
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(key, "ui", "hard", "stoat-runner", TimeSpan.FromMinutes(30)), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(key, "stoat-runner"), ct)).Released.ShouldBeTrue();

        // Reported after the agent exited: the claim is released by then, and the cost still lands.
        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(key, "stoat-runner", "s1", 22.46, 229, "claude-opus-5-5"), ct)).Recorded.ShouldBeTrue();
        // A fresh claim on the node does not reset what it has cost.
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(key, "ui", "hard", "stoat-runner", TimeSpan.FromMinutes(30)), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(key, "stoat-runner", "s2", 0.52, 4, "claude-opus-5-5"), ct)).Recorded.ShouldBeTrue();

        var status = PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("ui")!, await _host.Reader.LoadAsync(ct));
        status.Nodes.Single(x => x.Id == "hard").SpentUsd!.Value.ShouldBe(22.98, 0.0001);
        status.Nodes.Single(x => x.Id == "easy").SpentUsd.ShouldBeNull();
        status.SpentUsd.ShouldBe(22.98);
        status.CostedAttempts.ShouldBe(2);
    }

    [Fact]
    public async Task an_attempts_tokens_add_up_per_model_across_attempts_and_nodes()
    {
        var ct = TestContext.Current.CancellationToken;
        (await send(new ImportPlan("ui", Document, "seed"))).Succeeded.ShouldBeTrue();
        var hard = NodeClaim.KeyFor("ui", "hard");
        var easy = NodeClaim.KeyFor("ui", "easy");
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(hard, "ui", "hard", "stoat-runner", TimeSpan.FromMinutes(30)), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(easy, "ui", "easy", "stoat-runner", TimeSpan.FromMinutes(30)), ct)).Succeeded.ShouldBeTrue();

        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(hard, "stoat-runner", "s1", 1, 5, "claude-sonnet-5-5",
            [new ModelTokens("claude-sonnet-5-5", 10, 20, 300, 40)]), ct)).Recorded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(hard, "stoat-runner", "s2", 1, 5, "claude-sonnet-5-5",
            [new ModelTokens("claude-sonnet-5-5", 1, 2, 3, 4), new ModelTokens("claude-opus-5-5", 5, 5, 5, 5)]), ct)).Recorded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(easy, "stoat-runner", "s3", 1, 5, "claude-sonnet-5-5",
            [new ModelTokens("claude-sonnet-5-5", 100, 0, 0, 0)]), ct)).Recorded.ShouldBeTrue();

        var status = PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("ui")!, await _host.Reader.LoadAsync(ct));

        var node = status.Nodes.Single(x => x.Id == "hard").Usage!;
        node.Single(x => x.Model == "claude-sonnet-5-5").CacheRead.ShouldBe(303);
        node.Single(x => x.Model == "claude-opus-5-5").Total.ShouldBe(20);
        status.Usage!.Single(x => x.Model == "claude-sonnet-5-5").Input.ShouldBe(111);
    }

    [Fact]
    public async Task a_model_the_launch_did_not_ask_for_is_said_on_the_timeline()
    {
        var ct = TestContext.Current.CancellationToken;
        (await send(new ImportPlan("ui", Document, "seed"))).Succeeded.ShouldBeTrue();
        var key = NodeClaim.KeyFor("ui", "hard");
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(key, "ui", "hard", "stoat-runner", TimeSpan.FromMinutes(30)), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(key, "stoat-runner", "s1", 1, 5, "claude-sonnet-5-5",
            [new ModelTokens("claude-sonnet-5-5[1m]", 1, 1, 1, 1), new ModelTokens("claude-opus-5-5", 500, 500, 0, 0)]), ct)).Recorded.ShouldBeTrue();

        var plan = (await _host.Plans.LoadAsync(ct)).Find("ui")!;
        var timeline = await PlanTimeline.LoadAsync(_host.Services.GetRequiredService<IDocumentSessionFactory>(), "ui", plan.Document!.Nodes, 100, ct);

        timeline.ShouldContain(x => x.Summary.Contains("launched on claude-sonnet-5-5 and also used claude-opus-5-5 (1,000 tokens)"));
        timeline.ShouldNotContain(x => x.Summary.Contains("also used claude-sonnet"));
    }

    [Fact]
    public async Task a_cost_for_a_node_no_agent_ever_held_or_that_is_no_amount_is_refused()
    {
        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(NodeClaim.KeyFor("ui", "easy"), "stoat-runner", null, 1, null, null), ct))
            .Recorded.ShouldBeFalse();

        var key = NodeClaim.KeyFor("ui", "hard");
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(key, "ui", "hard", "stoat-runner", TimeSpan.FromMinutes(30)), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(key, "stoat-runner", null, -3, null, null), ct)).Recorded.ShouldBeFalse();
        (await _host.Bus.InvokeAsync<AttemptCostResult>(new ReportAttemptCost(key, "stoat-runner", null, double.NaN, null, null), ct)).Recorded.ShouldBeFalse();
    }
}
