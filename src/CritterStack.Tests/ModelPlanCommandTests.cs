using System.Net;
using System.Text;
using System.Text.Json;
using JasperFx.CommandLine;
using Shouldly;
using CritterStack.Coordination.Plans;
using CritterStack.ModelImport;

namespace CritterStack.Tests;

/// <summary>
/// <c>critterstack model plan</c> (critterstack#7): it asks the server to make or update the plan from the Event Model with
/// <c>POST /api/plans/from-model</c>, and says what changed. The server is faked here; nothing binds a port.
/// </summary>
public class ModelPlanCommandTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("critterstack-model-plan-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private static ModelInput parse(params string[] args)
        => (ModelInput)new ModelCommand().Usages.BuildInput(new Queue<string>(args), new ActivatorCommandCreator());

    private static readonly Func<string, string?> noEnvironment = _ => null;

    private static async Task<(int Code, string Output, string Error)> run(ModelInput input, HttpMessageHandler server,
        Func<string, string?>? environment = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await ModelPlan.RunAsync(input, new HttpClient(server), output, error, environment ?? noEnvironment);
        return (code, output.ToString(), error.ToString());
    }

    private static PlanFromModelResult answer(bool dryRun = false, bool creates = false) => new("shop", "Shop", dryRun, creates, "module",
        "schema: 1\nplan: shop\n", creates ? ["place-order", "gate-ordering", "review"] : ["cancel-order"], creates ? [] : ["order-summary"],
        [], creates ? [] : [new KeptNode("old-slice", "claimed by worker-1, so it stays though the model no longer derives it")],
        ["slice 'Audit' has no bound specification"], dryRun ? 0 : 3, []);

    [Fact]
    public void the_plan_verb_takes_its_flags_and_no_file()
    {
        var input = parse("plan", "--slug", "shop", "--title", "The shop", "--branch", "model/shop", "--gates", "chapter",
            "--repo", "JasperFx/shop", "--by", "jeremy", "-m", "Shop", "-u", "http://elsewhere:5600", "--dry-run", "--json");

        input.Action.ShouldBe("plan");
        input.FilePath.ShouldBeNullOrEmpty();
        input.SlugFlag.ShouldBe("shop");
        input.TitleFlag.ShouldBe("The shop");
        input.BranchFlag.ShouldBe("model/shop");
        input.GatesFlag.ShouldBe("chapter");
        input.RepoFlag.ShouldBe("JasperFx/shop");
        input.ByFlag.ShouldBe("jeremy");
        input.ModelFlag.ShouldBe("Shop");
        input.UrlFlag.ShouldBe("http://elsewhere:5600");
        input.DryRunFlag.ShouldBeTrue();
        input.JsonFlag.ShouldBeTrue();

        parse("plan", "model.json").FilePath.ShouldBe("model.json");
    }

    [Fact]
    public async Task it_posts_the_request_to_the_server_and_says_what_changed()
    {
        var server = new Server(HttpStatusCode.OK, JsonSerializer.Serialize(answer(), Web));

        var (code, output, _) = await run(parse("plan", "--slug", "shop", "--gates", "module", "--by", "jeremy"), server);

        code.ShouldBe(0);
        server.Uri!.ToString().ShouldBe("http://localhost:5525/api/plans/from-model");
        using var body = JsonDocument.Parse(server.Body!);
        body.RootElement.GetProperty("slug").GetString().ShouldBe("shop");
        body.RootElement.GetProperty("gates").GetString().ShouldBe("module");
        body.RootElement.GetProperty("by").GetString().ShouldBe("jeremy");
        body.RootElement.GetProperty("dryRun").GetBoolean().ShouldBeFalse();

        output.ShouldContain("plan 'shop' from model 'Shop', a gate per module");
        output.ShouldContain("  + cancel-order");
        output.ShouldContain("  ~ order-summary");
        output.ShouldContain("  = old-slice: claimed by worker-1");
        output.ShouldContain("  note: slice 'Audit' has no bound specification");
        output.ShouldContain("recorded 3 event(s)");
        // The YAML is for a dry run
        output.ShouldNotContain("schema: 1");
    }

    [Fact]
    public async Task include_derived_is_sent_and_what_the_server_left_out_is_said()
    {
        parse("plan").IncludeDerivedFlag.ShouldBeFalse();

        var server = new Server(HttpStatusCode.OK, JsonSerializer.Serialize(answer() with { LeftOut = ["GET /api/orders/{id}", "Order"] }, Web));
        var (code, output, _) = await run(parse("plan"), server);

        code.ShouldBe(0);
        using (var body = JsonDocument.Parse(server.Body!)) body.RootElement.GetProperty("includeDerived").GetBoolean().ShouldBeFalse();
        output.ShouldContain("  left out 2 slice(s) only derived from code that bind no specification (--include-derived makes nodes for them):");
        output.ShouldContain("    · GET /api/orders/{id}");
        output.ShouldContain("    · Order");

        var including = new Server(HttpStatusCode.OK, JsonSerializer.Serialize(answer(), Web));
        (await run(parse("plan", "--include-derived"), including)).Code.ShouldBe(0);
        using (var body = JsonDocument.Parse(including.Body!)) body.RootElement.GetProperty("includeDerived").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task a_dry_run_prints_the_yaml_and_the_url_comes_from_the_environment()
    {
        var server = new Server(HttpStatusCode.OK, JsonSerializer.Serialize(answer(dryRun: true, creates: true), Web));

        var (code, output, _) = await run(parse("plan", "--dry-run"), server, x => x == "CRITTERSTACK_URL" ? "http://box:6000/" : null);

        code.ShouldBe(0);
        server.Uri!.ToString().ShouldBe("http://box:6000/api/plans/from-model");
        output.ShouldContain("(dry run: nothing imported)");
        output.ShouldContain("would create the plan with 3 node(s)");
        output.ShouldContain("schema: 1\nplan: shop");
    }

    [Fact]
    public async Task a_model_file_is_sent_in_place_of_the_one_the_server_holds()
    {
        var file = Path.Combine(_directory, "model.json");
        await File.WriteAllTextAsync(file, await PlanFromModelTests.BoardModelJson("k9crush.yaml"), TestContext.Current.CancellationToken);
        var server = new Server(HttpStatusCode.OK, JsonSerializer.Serialize(answer(), Web));

        (await run(parse("plan", file), server)).Code.ShouldBe(0);

        using var body = JsonDocument.Parse(server.Body!);
        body.RootElement.GetProperty("descriptor").GetProperty("name").GetString().ShouldBe("K9crush");
    }

    [Fact]
    public async Task a_refusal_is_said_and_exits_one()
    {
        // The one error body (critterstack#90): a ProblemDetails, its reasons in `errors`, the plan's slug beside them.
        var refused = """{"title":"Bad Request","status":400,"detail":"plan 'shop' shares no slice with the model","errors":["plan 'shop' shares no slice with the model"],"slug":"shop","model":"Shop"}""";
        var (code, output, _) = await run(parse("plan"), new Server(HttpStatusCode.BadRequest, refused));

        code.ShouldBe(1);
        output.ShouldContain("nothing imported into plan 'shop'");
        output.ShouldContain("✕ plan 'shop' shares no slice with the model");
    }

    [Fact]
    public async Task json_passes_the_servers_answer_through()
    {
        var body = JsonSerializer.Serialize(answer(), Web);
        var (code, output, _) = await run(parse("plan", "--json"), new Server(HttpStatusCode.OK, body));

        code.ShouldBe(0);
        output.Trim().ShouldBe(body);
    }

    [Fact]
    public async Task with_no_server_a_dry_run_of_a_model_file_derives_the_plan_here_as_a_new_one()
    {
        var file = Path.Combine(_directory, "model.json");
        await File.WriteAllTextAsync(file, await PlanFromModelTests.BoardModelJson("k9crush.yaml"), TestContext.Current.CancellationToken);

        var (code, output, error) = await run(parse("plan", file, "--dry-run"), new Unreachable());

        code.ShouldBe(0);
        error.ShouldContain("not compared with any stored plan");
        output.ShouldContain("plan 'k9crush' from model 'K9crush', a gate per chapter (dry run: nothing imported)");
        output.ShouldContain("- id: detect-mutual-match");
    }

    [Fact]
    public async Task with_no_server_and_nothing_in_hand_it_says_how_to_reach_one()
    {
        var (code, _, error) = await run(parse("plan"), new Unreachable());

        code.ShouldBe(1);
        error.ShouldContain("could not reach http://localhost:5525/api/plans/from-model");
    }

    [Fact]
    public async Task an_unknown_gate_grouping_or_a_missing_file_is_refused_before_any_request()
    {
        var server = new Server(HttpStatusCode.OK, "{}");

        (await run(parse("plan", "--gates", "repository"), server)).Error.ShouldContain("--gates 'repository' is not one of");
        (await run(parse("plan", Path.Combine(_directory, "nope.json")), server)).Error.ShouldContain("no file at");
        server.Uri.ShouldBeNull();
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private sealed class Server(HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Connection refused");
    }
}
