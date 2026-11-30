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
}
