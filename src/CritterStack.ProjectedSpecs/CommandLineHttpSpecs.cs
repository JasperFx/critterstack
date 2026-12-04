using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using Microsoft.Extensions.DependencyInjection;
using CritterStack.Coordination.Supervisor;
using CritterStack.Hosting;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The command line that talks to a running server (critterstack#32): <c>critterstack mcp list|call</c> and
/// <c>critterstack events</c>, each run against the booted host in process. No port is bound.
/// </summary>
[BobcatFeature("Command Line Http"), BobcatScenario]
public class CommandLineHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private static McpCommand.Options mcp(string verb, string? tool = null, string? arguments = null, bool json = false)
        => new(verb, tool, arguments, json, "http://localhost");

    [Fact]
    public async Task A_script_lists_the_mcp_tools_and_calls_one_without_speaking_json_rpc()
    {
        // When a script lists the tools
        var output = new StringWriter();
        (await McpCommand.RunAsync(mcp("list"), Host.Server.CreateClient(), output, new StringWriter(), ct)).ShouldBe(0);

        // Then each is named with the first sentence of what it does
        output.ToString().ShouldContain("next_ready_nodes");
        output.ToString().ShouldContain("await_events");

        // And a call prints the tool's own answer
        var called = new StringWriter();
        (await McpCommand.RunAsync(mcp("call", "list_plans"), Host.Server.CreateClient(), called, new StringWriter(), ct)).ShouldBe(0);
        JsonNode.Parse(called.ToString()).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_tool_that_refuses_exits_non_zero_with_its_answer_printed()
    {
        var output = new StringWriter();

        var exit = await McpCommand.RunAsync(mcp("call", "plan_status", """{"slug": "no-such-plan"}"""), Host.Server.CreateClient(), output,
            new StringWriter(), ct);

        exit.ShouldBe(1);
        output.ToString().ShouldContain("no plan 'no-such-plan'");
    }

    [Fact]
    public async Task Arguments_that_are_not_a_json_object_are_refused_before_anything_is_sent()
    {
        var log = new StringWriter();
        (await McpCommand.RunAsync(mcp("call", "plan_status", "[1, 2]"), Host.Server.CreateClient(), new StringWriter(), log, ct)).ShouldBe(2);
        log.ToString().ShouldContain("must be a JSON object");
    }

    [Fact]
    public async Task A_watcher_stops_at_the_first_event_it_waits_for()
    {
        // Given the stream holds a node's status change and then its PR's checks passing
        var events = Host.Services.GetRequiredService<SupervisorLog>();
        var start = (await events.ReadAsync(null, 1, ct)).Cursor;
        await events.AppendAsync([
            new SupervisorEvent { Kind = SupervisorKinds.NodeStatus, At = DateTimeOffset.UtcNow, Summary = "fix is pr-open" },
            new SupervisorEvent
            {
                Kind = SupervisorKinds.ChecksPassed, At = DateTimeOffset.UtcNow, Summary = "JasperFx/bobcat#5 checks passed",
                Repository = "JasperFx/bobcat", Pr = 5
            }
        ], null, ct);

        // When a script waits from before them for that PR's checks to finish
        var output = new StringWriter();
        var log = new StringWriter();
        var errors = new List<string>();
        var options = new EventsCommand.Options(null, null, start, EventsCommand.ParsePredicate("checks-passed|checks-failed pr=JasperFx/bobcat#5", errors),
            [], TimeSpan.FromSeconds(10), false, "http://localhost");
        var exit = await EventsCommand.RunAsync(options, Host.Server.CreateClient(), output, log, ct);

        // Then it prints both events off the stream, one terse line each ending with its cursor, and stops at the second
        exit.ShouldBe(0);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(2);
        lines[0].ShouldStartWith("node-status - fix is pr-open  @");
        lines[1].ShouldStartWith("checks-passed - JasperFx/bobcat#5 checks passed  @");
        log.ToString().ShouldContain("resume with --since");

        // And --json prints the events whole, --kinds only those it names
        var json = new StringWriter();
        (await EventsCommand.RunAsync(options with { Json = true, Kinds = ["checks-passed"] }, Host.Server.CreateClient(), json, new StringWriter(), ct))
            .ShouldBe(0);
        JsonNode.Parse(json.ToString().Trim())!["kind"]!.GetValue<string>().ShouldBe("checks-passed");
    }

    [Fact]
    public async Task A_watcher_whose_event_never_comes_says_so_when_its_time_is_up()
    {
        var start = (await Host.Services.GetRequiredService<SupervisorLog>().ReadAsync(null, 1, ct)).Cursor;
        var log = new StringWriter();
        var options = new EventsCommand.Options(null, null, start, EventsCommand.ParsePredicate("pr-merged", []), [], TimeSpan.FromSeconds(1), false,
            "http://localhost");

        (await EventsCommand.RunAsync(options, Host.Server.CreateClient(), new StringWriter(), log, ct)).ShouldBe(1);
        log.ToString().ShouldContain("no pr-merged within 1s");
    }
}
