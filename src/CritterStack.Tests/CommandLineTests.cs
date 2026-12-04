using System.Text.Json.Nodes;
using Shouldly;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary>What <c>critterstack mcp</c> and <c>critterstack events</c> read off their command line and off a response (critterstack#32).
/// Against a running host they are specified in CritterStack.ProjectedSpecs' CommandLineHttpSpecs.</summary>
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
            ["events", "--plan", "net11", "--kinds", "checks-passed,checks-failed", "--until", "checks-passed|checks-failed pr=JasperFx/wolverine#6150",
             "--timeout", "20m"], none, errors)!;

        errors.ShouldBeEmpty();
        options.Kinds.ShouldBe(["checks-passed", "checks-failed"]);
        options.Until!.Kinds.ShouldBe(["checks-passed", "checks-failed"]);
        options.Until.Fields["pr"].ShouldBe("JasperFx/wolverine#6150");
        options.Timeout.ShouldBe(TimeSpan.FromMinutes(20));
        EventsCommand.StreamQuery(options).ShouldBe("api/events/stream?plan=net11");

        // The flags still narrow --until, and say what is wrong.
        EventsCommand.Parse(["events", "--until", "checks-passed", "--pr", "JasperFx/wolverine#6150"], none, errors)!.Until!.Fields["pr"]
            .ShouldBe("JasperFx/wolverine#6150");
        EventsCommand.Parse(["events", "--until", "checks-passed", "--pr", "6150"], none, errors).ShouldBeNull();
        errors.ShouldContain("--pr '6150' is not owner/name#n");
        EventsCommand.Parse(["events", "--until", "pr=JasperFx/x#1"], none, errors).ShouldBeNull();
    }

    [Fact]
    public void a_wait_stops_only_at_its_kind_on_its_pr_and_never_at_a_snapshot()
    {
        var errors = new List<string>();
        var until = EventsCommand.ParsePredicate("checks-passed pr=JasperFx/wolverine#6150", errors)!;

        EventsCommand.Stops(until, JsonNode.Parse("""{"type":"activity","kind":"checks-passed","repository":"JasperFx/wolverine","pr":6150}""")!).ShouldBeTrue();
        EventsCommand.Stops(until, JsonNode.Parse("""{"type":"activity","kind":"checks-passed","repository":"JasperFx/wolverine","pr":6151}""")!).ShouldBeFalse();
        EventsCommand.Stops(until, JsonNode.Parse("""{"type":"activity","kind":"checks-failed","repository":"JasperFx/wolverine","pr":6150}""")!).ShouldBeFalse();
        EventsCommand.Stops(until, JsonNode.Parse("""{"type":"snapshot","kind":"checks-passed"}""")!).ShouldBeFalse();

        var byNode = EventsCommand.ParsePredicate("checks-passed node=net11/wv-tfm", errors)!;
        EventsCommand.Stops(byNode, JsonNode.Parse("""{"type":"activity","kind":"checks-passed","nodes":[{"plan":"net11","node":"wv-tfm"}]}""")!).ShouldBeTrue();
        EventsCommand.Stops(EventsCommand.ParsePredicate("checks-passed node=wv-tfm", errors)!,
            JsonNode.Parse("""{"type":"activity","kind":"checks-passed","nodes":[{"plan":"net11","node":"wv-tfm"}]}""")!).ShouldBeTrue();

        // Any other field compares as text, without case.
        EventsCommand.Stops(EventsCommand.ParsePredicate("progress-step state=FAILED", errors)!,
            JsonNode.Parse("""{"type":"activity","kind":"progress-step","state":"failed"}""")!).ShouldBeTrue();
    }

    [Fact]
    public async Task a_watcher_connects_again_from_its_last_cursor_when_the_server_goes_away_and_says_so_once()
    {
        var handler = new RestartingServer();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var output = new StringWriter();
        var log = new StringWriter();
        var options = new EventsCommand.Options(null, null, null, EventsCommand.ParsePredicate("checks-passed", []), [], TimeSpan.FromSeconds(10), false,
            "http://localhost");

        (await EventsCommand.RunAsync(options, http, output, log, TestContext.Current.CancellationToken, TimeSpan.FromMilliseconds(10))).ShouldBe(0);

        output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).ShouldBe([
            "node-status - first  @7.0.a",
            "checks-passed - second  @8.0.a"]);
        handler.Resumed.ShouldBe([null, "7.0.a", "7.0.a"]);
        log.ToString().Split('\n').Count(x => x.Contains("connecting again")).ShouldBe(1);
    }

    /// <summary>Answers one event and closes the stream, then refuses once (a restart), then answers the next event.</summary>
    private sealed class RestartingServer : HttpMessageHandler
    {
        public List<string?> Resumed { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Resumed.Add(request.Headers.TryGetValues("Last-Event-ID", out var ids) ? ids.First() : null);
            return Resumed.Count switch
            {
                1 => Task.FromResult(sse("id: 7.0.a\nevent: activity\ndata: {\"type\":\"activity\",\"kind\":\"node-status\",\"summary\":\"first\"}\n\n")),
                2 => throw new HttpRequestException("connection refused"),
                _ => Task.FromResult(sse("id: 8.0.a\nevent: activity\ndata: {\"type\":\"activity\",\"kind\":\"checks-passed\",\"summary\":\"second\"}\n\n"))
            };
        }

        private static HttpResponseMessage sse(string body)
            => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "text/event-stream") };
    }

    [Fact]
    public void an_event_is_one_terse_line_ending_with_its_cursor()
    {
        var e = JsonNode.Parse("""{"kind":"checks-failed","summary":"JasperFx/wolverine#5475 CI failed at 9c2e41b","nodes":[{"plan":"net11","node":"wolverine-tfm"}]}""")!;

        EventsCommand.LineOf(e, "1843.27.3fa9c2d1").ShouldBe("checks-failed net11/wolverine-tfm JasperFx/wolverine#5475 CI failed at 9c2e41b  @1843.27.3fa9c2d1");
        EventsCommand.LineOf(JsonNode.Parse("""{"kind":"sweep-resumed","summary":"the sweep is back"}""")!, null).ShouldBe("sweep-resumed - the sweep is back");
    }
}

/// <summary>What <c>critterstack plan</c> reads off its command line (critterstack#43). Against a host: PlanCommandHttpSpecs.</summary>
public class PlanCommandLineTests
{
    private static PlanCommand.Options? parse(List<string> errors, params string[] args) => PlanCommand.Parse(["plan", .. args], _ => null, "jeremy", errors);

    [Fact]
    public void each_verb_takes_its_own_arguments()
    {
        var errors = new List<string>();
        parse(errors, "create", "train", "--repo", "bobcat=JasperFx/bobcat")!.Repos!["bobcat"].ShouldBe("JasperFx/bobcat");
        parse(errors, "import", "a.yaml", "b.yaml")!.Positional.ShouldBe(["a.yaml", "b.yaml"]);
        parse(errors, "add-node", "train", "--file", "node.yaml")!.File.ShouldBe("node.yaml");
        parse(errors, "bind", "train", "fix", "--issue", "12", "--repo", "bobcat")!.Repo.ShouldBe("bobcat");
        parse(errors, "list")!.By.ShouldBe("jeremy");
        errors.ShouldBeEmpty();
    }

    [Fact]
    public void a_wrong_command_line_says_what_is_wrong()
    {
        var errors = new List<string>();
        parse(errors, "rescan").ShouldBeNull();
        errors.Single().ShouldStartWith("'rescan' is not one of");

        errors.Clear();
        parse(errors, "link", "train", "gate").ShouldBeNull();
        errors.Single().ShouldBe("plan link takes 3 arguments, not 2");

        errors.Clear();
        parse(errors, "bind", "train", "fix").ShouldBeNull();
        errors.Single().ShouldBe("plan bind takes --issue <n> or --pr <n>");
    }

    [Fact]
    public void a_node_is_read_as_a_plan_document_writes_it()
    {
        var errors = new List<string>();
        var node = CritterStack.Coordination.PlanParser.ParseNodeSpec("id: take\nkind: consume\nbumped_by: release\ndepends_on: [ship]\n", errors)!;

        errors.ShouldBeEmpty();
        (node.Id, node.BumpedBy).ShouldBe(("take", "release"));
        node.DependsOn.ShouldBe(["ship"]);

        CritterStack.Coordination.PlanParser.ParseNodeSpec("id: x\nnope: 1\n", errors).ShouldBeNull();
        errors.Single().ShouldContain("unknown key 'nope'");
    }
}
