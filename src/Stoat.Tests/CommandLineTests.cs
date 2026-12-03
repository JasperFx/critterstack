using System.Text.Json.Nodes;
using Shouldly;
using Stoat.Hosting;

namespace Stoat.Tests;

/// <summary>What <c>critterstack mcp</c> and <c>critterstack events</c> read off their command line and off a response (critterstack#32).
/// Against a running host they are specified in Stoat.ProjectedSpecs' CommandLineHttpSpecs.</summary>
public class CommandLineTests
{
    private static string? none(string _) => null;

    [Fact]
    public void mcp_call_takes_a_tool_and_its_arguments()
    {
        var errors = new List<string>();
        var options = McpCommand.Parse(["mcp", "call", "plan_status", """{"slug":"x"}""", "--url", "http://localhost:6000"], none, errors)!;

        errors.ShouldBeEmpty();
        (options.Verb, options.Tool, options.Arguments, options.Url).ShouldBe(("call", "plan_status", """{"slug":"x"}""", "http://localhost:6000"));
        McpCommand.Parse(["mcp", "list"], none, errors)!.Url.ShouldBe("http://localhost:5525");
    }

    [Fact]
    public void mcp_without_a_verb_or_a_tool_says_what_it_needs()
    {
        var errors = new List<string>();
        McpCommand.Parse(["mcp"], none, errors).ShouldBeNull();
        errors.ShouldBe(["say list or call"]);

        errors.Clear();
        McpCommand.Parse(["mcp", "call"], none, errors).ShouldBeNull();
        errors.Single().ShouldStartWith("call needs the tool's name");
    }

    [Fact]
    public void the_answer_is_read_from_plain_json_or_an_event_stream()
    {
        McpCommand.AnswerOf("""{"jsonrpc":"2.0","id":1}""").ShouldBe("""{"jsonrpc":"2.0","id":1}""");
        McpCommand.AnswerOf("event: message\r\ndata: {\"jsonrpc\":\"2.0\",\"id\":1}\r\n\r\n").ShouldBe("""{"jsonrpc":"2.0","id":1}""");
    }

    [Fact]
    public void a_tool_refused_when_its_answer_is_an_object_with_an_error()
    {
        McpCommand.Refused("""{"error":"no plan 'x'"}""").ShouldBeTrue();
        McpCommand.Refused("""{"plans":[]}""").ShouldBeFalse();
        McpCommand.Refused("not json").ShouldBeFalse();
    }

    [Fact]
    public void events_reads_its_filters_and_what_it_waits_for()
    {
        var errors = new List<string>();
        var options = EventsCommand.Parse(
            ["events", "--plan", "net11", "--until", "checks-passed, checks-failed", "--pr", "JasperFx/wolverine#6150", "--timeout", "20m"], none, errors)!;

        errors.ShouldBeEmpty();
        options.Until.ShouldBe(["checks-passed", "checks-failed"]);
        options.Timeout.ShouldBe(TimeSpan.FromMinutes(20));
        EventsCommand.Query(options, "12.3.ab", 240).ShouldBe("api/events?wait=240&since=12.3.ab&plan=net11");

        EventsCommand.Parse(["events", "--pr", "6150"], none, errors).ShouldBeNull();
        errors.ShouldContain("--pr '6150' is not owner/name#n");
    }

    [Fact]
    public void a_wait_stops_only_at_its_kind_on_its_pr_and_never_at_a_snapshot()
    {
        var options = new EventsCommand.Options("net11", null, null, ["checks-passed"], "JasperFx/wolverine#6150", null, null, false, "http://localhost");

        EventsCommand.Stops(options, JsonNode.Parse("""{"type":"activity","kind":"checks-passed","repository":"JasperFx/wolverine","pr":6150}""")!).ShouldBeTrue();
        EventsCommand.Stops(options, JsonNode.Parse("""{"type":"activity","kind":"checks-passed","repository":"JasperFx/wolverine","pr":6151}""")!).ShouldBeFalse();
        EventsCommand.Stops(options, JsonNode.Parse("""{"type":"activity","kind":"checks-failed","repository":"JasperFx/wolverine","pr":6150}""")!).ShouldBeFalse();
        EventsCommand.Stops(options, JsonNode.Parse("""{"type":"snapshot","kind":"checks-passed"}""")!).ShouldBeFalse();

        var byNode = options with { Pr = null, Node = "net11/wv-tfm" };
        EventsCommand.Stops(byNode, JsonNode.Parse("""{"type":"activity","kind":"checks-passed","nodes":[{"plan":"net11","node":"wv-tfm"}]}""")!).ShouldBeTrue();
        EventsCommand.Stops(byNode with { Node = "wv-tfm" },
            JsonNode.Parse("""{"type":"activity","kind":"checks-passed","nodes":[{"plan":"net11","node":"wv-tfm"}]}""")!).ShouldBeTrue();
    }
}
