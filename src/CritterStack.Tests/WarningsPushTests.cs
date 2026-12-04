using System.Net;
using Shouldly;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary><c>critterstack warnings push</c> hands a tool's --json to critterstack and prints it as text.</summary>
public class WarningsPushTests
{
    private const string Scaffold =
        """
        { "model": "CritterCrush", "notices": [
          { "kind": "Warning", "code": "no-aggregate", "subject": "ApproveAdoption", "message": "The model names no aggregate ApproveAdoption decides against.", "path": "Features/ApproveAdoption.cs" }
        ] }
        """;

    private sealed class Recording(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add((request.Method, request.RequestUri!.AbsolutePath, await request.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(status) { Content = new StringContent("{}") };
        }
    }

    private static async Task<(int Exit, string Output, string Log, Recording Http)> push(
        string body, string? source = null, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new Recording(status);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5526/") };
        var output = new StringWriter();
        var log = new StringWriter();
        var exit = await WarningsPush.RunAsync(new WarningsPush.Options(source, "http://localhost:5526", null), body, http, output, log);
        return (exit, output.ToString(), log.ToString(), handler);
    }

    [Fact]
    public async Task it_puts_the_report_as_it_came_and_prints_each_warning()
    {
        var (exit, output, log, http) = await push(Scaffold);

        exit.ShouldBe(0);
        http.Sent.Single().ShouldBe((HttpMethod.Put, "/api/event-model-warnings", Scaffold));
        output.ShouldContain("⚠ ApproveAdoption [no-aggregate] The model names no aggregate ApproveAdoption decides against.");
        output.ShouldContain("in: Features/ApproveAdoption.cs");
        log.ShouldContain("recorded 1 warning from wolverine scaffold for CritterCrush");
    }

    [Fact]
    public async Task a_named_source_goes_to_its_own_route()
        => (await push(Scaffold, "billing-scaffold")).Http.Sent.Single().Path.ShouldBe("/api/event-model-warnings/billing-scaffold");

    [Fact]
    public async Task it_says_plainly_when_critterstack_did_not_take_it()
    {
        var (exit, _, log, _) = await push(Scaffold, status: HttpStatusCode.BadRequest);
        exit.ShouldBe(1);
        log.ShouldContain("NOT recorded");
    }

    [Fact]
    public async Task a_body_that_is_neither_tool_is_never_sent()
    {
        var (exit, _, log, http) = await push("""{ "name": "an event model descriptor" }""");
        exit.ShouldBe(2);
        http.Sent.ShouldBeEmpty();
        log.ShouldContain("neither `notices`");
    }

    [Fact]
    public void it_reads_its_options()
    {
        var errors = new List<string>();
        WarningsPush.Parse(["warnings", "push", "--source", "billing", "--url", "http://box:5526", "scaffold.json"], _ => null, errors)
            .ShouldBe(new WarningsPush.Options("billing", "http://box:5526", "scaffold.json"));
        WarningsPush.Parse(["warnings", "push", "--bogus"], _ => null, errors).ShouldBeNull();
        errors.Single().ShouldContain("--bogus");
    }
}
