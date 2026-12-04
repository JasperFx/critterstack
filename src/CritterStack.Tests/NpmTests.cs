using System.Net;
using Microsoft.Extensions.Configuration;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;

namespace CritterStack.Tests;

/// <summary>
/// Npm as a publish/consume source. Nothing new in the model: a publish node whose
/// feed is <c>npmjs.org</c> is done when the version is observed on the registry, and a consume
/// node whose <c>manifest</c> is a <c>package.json</c> is done when the committed pin reaches it.
/// The same two observations that drive a NuGet release train, from two new places.
/// </summary>
public class NpmRegistryFeedTests
{
    private const string Abbreviated =
        """
        {
          "name": "@jasperfx/event-model-vue",
          "dist-tags": { "latest": "0.2.0" },
          "versions": {
            "0.1.0": { "dist": {} },
            "0.2.0": { "dist": {} }
          }
        }
        """;

    [Fact]
    public void a_scoped_name_has_its_slash_encoded_for_the_registry()
    {
        NpmRegistryFeed.PathFor("@jasperfx/event-model-vue").ShouldBe("@jasperfx%2fevent-model-vue");
        NpmRegistryFeed.PathFor("left-pad").ShouldBe("left-pad");
    }

    [Fact]
    public void versions_are_the_keys_of_the_versions_object()
    {
        NpmRegistryFeed.ParseVersions(Abbreviated).ShouldBe(["0.1.0", "0.2.0"]);
    }

    [Fact]
    public void the_latest_dist_tag_counts_even_when_the_versions_object_lags_it()
    {
        // A partially stale document: the tag moved, the version map has not caught up.
        NpmRegistryFeed.ParseVersions("""{ "dist-tags": { "latest": "0.3.0" }, "versions": { "0.2.0": {} } }""")
            .ShouldBe(["0.2.0", "0.3.0"]);
    }

    [Fact]
    public async Task a_package_not_published_yet_is_no_versions_not_an_error()
    {
        var feed = new NpmRegistryFeed(client(HttpStatusCode.NotFound, ""), "https://registry.example/", null);
        (await feed.GetVersionsAsync("@jasperfx/new", CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    public async Task a_stale_read_after_a_fresh_one_never_retracts_a_published_version()
    {
        // The CDN answers the fresh document, then a stale one from before the publish. A publish
        // node that fell back from done to waiting would re-block everything it had released.
        var handler = new SequenceHandler(
            (HttpStatusCode.OK, Abbreviated),
            (HttpStatusCode.OK, """{ "versions": { "0.1.0": {} } }"""));
        var feed = new NpmRegistryFeed(new HttpClient(handler), "https://registry.example", null);

        (await feed.GetVersionsAsync("@jasperfx/event-model-vue", CancellationToken.None)).ShouldBe(["0.1.0", "0.2.0"]);
        (await feed.GetVersionsAsync("@jasperfx/event-model-vue", CancellationToken.None)).ShouldBe(["0.1.0", "0.2.0"]);

        handler.Requests.ShouldAllBe(r => r == "https://registry.example/@jasperfx%2fevent-model-vue");
    }

    [Fact]
    public void npmjs_org_resolves_to_the_public_registry_and_a_registry_key_to_a_private_one()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CritterStack:Feeds:internal-npm:Registry"] = "https://npm.internal.example/",
                ["CritterStack:Feeds:internal-npm:Password"] = "token"
            })
            .Build();
        var feeds = new NuGetFeeds(configuration, new StubFactory());

        feeds.Resolve(NuGetFeeds.NpmFeedName).ShouldBeOfType<NpmRegistryFeed>();
        feeds.Resolve("internal-npm").ShouldBeOfType<NpmRegistryFeed>();
        feeds.Resolve(NuGetFeeds.DefaultFeedName).ShouldBeOfType<FlatContainerFeed>();
        feeds.Resolve("nobody-configured-this").ShouldBeNull();
    }

    private static HttpClient client(HttpStatusCode status, string body) => new(new SequenceHandler((status, body)));

    /// <summary>Answers each request with the next canned response, repeating the last.</summary>
    private sealed class SequenceHandler : HttpMessageHandler
    {
        private readonly (HttpStatusCode Status, string Body)[] _responses;
        private int _next;
        public List<string> Requests { get; } = [];

        public SequenceHandler(params (HttpStatusCode, string)[] responses) => _responses = responses;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.ToString());
            var (status, body) = _responses[Math.Min(_next++, _responses.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class StubFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}

public class NpmPinTests
{
    private const string PackageJson =
        """
        {
          "name": "critterwatch-frontend",
          "dependencies": { "@jasperfx/event-model-vue": "0.2.0", "vue": "^3.5.30" },
          "devDependencies": { "vitest": "~4.1.0" }
        }
        """;

    [Fact]
    public void a_named_manifest_rides_the_same_query_as_the_conventional_files()
    {
        var query = PackagePins.BuildQuery("JasperFx", "CritterWatch", ["src/CritterWatch.FrontEnd/package.json"]);

        query.ShouldContain("HEAD:Directory.Packages.props");
        query.ShouldContain("HEAD:src/Directory.Packages.props");
        query.ShouldContain("m0: object(expression: \"HEAD:src/CritterWatch.FrontEnd/package.json\")");
    }

    [Fact]
    public void a_named_manifest_comes_back_by_its_path()
    {
        var files = PackagePins.ParseResponse(
            """
            { "data": { "repository": { "root": null, "src": null, "m0": { "text": "{}" } } } }
            """,
            ["src/CritterWatch.FrontEnd/package.json"]);

        files.ShouldBe([("src/CritterWatch.FrontEnd/package.json", "{}")]);
    }

    [Theory]
    [InlineData("@jasperfx/event-model-vue", "0.2.0")]
    [InlineData("vue", "3.5.30")]
    [InlineData("vitest", "4.1.0")]
    public void a_package_json_pin_is_the_floor_of_its_range_in_any_dependency_section(string package, string floor)
    {
        var files = new[] { ("web/package.json", PackageJson) };
        PackagePins.FindPinIn(files, "web/package.json", package).ShouldBe((floor, "web/package.json"));
    }

    [Fact]
    public void a_manifest_that_is_there_but_does_not_depend_on_the_package_names_its_source()
    {
        var files = new[] { ("package.json", PackageJson) };
        PackagePins.FindPinIn(files, "package.json", "react").ShouldBe((null, "package.json"));
    }

    [Fact]
    public void a_manifest_that_is_not_there_has_no_source_at_all()
    {
        PackagePins.FindPinIn([], "package.json", "vue").ShouldBe((null, null));
    }

    [Fact]
    public void a_named_csproj_is_read_as_msbuild()
    {
        var files = new[] { ("src/App/App.csproj", """<Project><ItemGroup><PackageReference Include="X" Version="1.2.0" /></ItemGroup></Project>""") };
        PackagePins.FindPinIn(files, "src/App/App.csproj", "X").ShouldBe(("1.2.0", "src/App/App.csproj"));
    }

    [Theory]
    [InlineData("0.2.0", "0.2.0")]
    [InlineData("^0.2.0", "0.2.0")]
    [InlineData("~0.2.0", "0.2.0")]
    [InlineData(">=0.2.0", "0.2.0")]
    [InlineData("=0.2.0", "0.2.0")]
    [InlineData("v0.2.0", "0.2.0")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.2")]
    [InlineData("npm:@jasperfx/event-model-vue@^0.2.0", "0.2.0")]
    // No single floor — returned verbatim, so the node waits and says what is pinned.
    [InlineData("*", "*")]
    [InlineData("latest", "latest")]
    [InlineData("1.x", "1.x")]
    [InlineData(">=1.0.0 <2.0.0", ">=1.0.0 <2.0.0")]
    [InlineData("^1.0.0 || ^2.0.0", "^1.0.0 || ^2.0.0")]
    [InlineData("workspace:*", "workspace:*")]
    [InlineData("github:jasperfx/thing", "github:jasperfx/thing")]
    public void an_npm_spec_pins_the_version_it_guarantees(string spec, string pinned)
    {
        PackagePins.NpmFloor(spec).ShouldBe(pinned);
    }

    [Fact]
    public void a_package_json_that_will_not_parse_defines_nothing()
    {
        PackagePins.FindPinIn([("package.json", "{ not json")], "package.json", "vue").ShouldBe((null, "package.json"));
    }
}

public class NpmPlanTests
{
    private const string Train =
        """
        schema: 1
        plan: viewer
        nodes:
          - id: ship-renderer
            kind: publish
            package: "@jasperfx/event-model-vue"
            feed: npmjs.org
            version: 0.2.0
          - id: take-renderer
            kind: consume
            repo: JasperFx/CritterWatch
            package: "@jasperfx/event-model-vue"
            manifest: src/CritterWatch.FrontEnd/package.json
            depends_on: [ship-renderer]
        """;

    private static RegisteredPlan plan(string yaml)
    {
        var result = PlanParser.Parse(yaml);
        result.Errors.ShouldBeEmpty();
        return new RegisteredPlan("viewer", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);
    }

    private static ObservationStores stores(string[] onRegistry, string? pinned, string? source)
    {
        var npm = new NuGetStatusCache();
        npm.Upsert(new NuGetObservation("npmjs.org", "@jasperfx/event-model-vue", onRegistry, null, DateTimeOffset.UtcNow));

        var pins = new PackagePinCache();
        pins.Upsert(new PackagePin("JasperFx/CritterWatch", "@jasperfx/event-model-vue", pinned, source, DateTimeOffset.UtcNow));

        return ObservationStores.Empty() with { NuGet = npm, Pins = pins };
    }

    [Fact]
    public void the_manifest_round_trips_through_the_parser()
    {
        var node = plan(Train).Document!.FindNode("take-renderer")!;
        node.Manifest.ShouldBe("src/CritterWatch.FrontEnd/package.json");
        PlanParser.ToSpec(node).Manifest.ShouldBe("src/CritterWatch.FrontEnd/package.json");
    }

    [Fact]
    public void the_publish_is_done_on_the_registry_and_the_consume_when_the_package_json_catches_up()
    {
        var view = PlanStatus.For(plan(Train),
            stores(["0.1.0", "0.2.0"], pinned: "0.2.0", source: "src/CritterWatch.FrontEnd/package.json"));

        view.Nodes.Single(x => x.Id == "ship-renderer").Status.ShouldBe("done");
        var take = view.Nodes.Single(x => x.Id == "take-renderer");
        take.Status.ShouldBe("done");
        take.Detail.ShouldBe("pinned 0.2.0 (published 0.2.0)");
    }

    [Fact]
    public void the_consume_is_blocked_until_the_version_is_on_the_registry()
    {
        var view = PlanStatus.For(plan(Train),
            stores(["0.1.0"], pinned: "0.1.0", source: "src/CritterWatch.FrontEnd/package.json"));

        view.Nodes.Single(x => x.Id == "ship-renderer").Status.ShouldBe("waiting");
        var take = view.Nodes.Single(x => x.Id == "take-renderer");
        take.Status.ShouldBe("waiting");
        take.Ready.ShouldBeFalse();
    }

    [Fact]
    public void a_named_manifest_the_repository_does_not_have_is_a_wiring_fault()
    {
        var view = PlanStatus.For(plan(Train), stores(["0.2.0"], pinned: null, source: null));

        var take = view.Nodes.Single(x => x.Id == "take-renderer");
        take.Status.ShouldBe("missing");
        take.Detail.ShouldBe("src/CritterWatch.FrontEnd/package.json not found at HEAD of JasperFx/CritterWatch");
    }

    [Theory]
    [InlineData("issue", "repo: JasperFx/x")]
    [InlineData("publish", "package: x\n    version: 1.0.0")]
    [InlineData("test-run-gate", "")]
    [InlineData("slice", "pattern: command")]
    public void a_manifest_is_refused_on_every_kind_but_consume(string kind, string fields)
    {
        var result = PlanParser.Parse(
            $"""
            schema: 1
            plan: p
            nodes:
              - id: n
                kind: {kind}
                {fields}
                manifest: package.json
            """);

        result.Errors.ShouldContain(e => e.Contains("'manifest' does not apply to this node kind"));
    }

    [Theory]
    [InlineData("/package.json")]
    [InlineData("../other/package.json")]
    [InlineData("web//package.json")]
    [InlineData("web\\\\package.json")]
    [InlineData("C:/x/package.json")]
    public void a_manifest_must_be_a_plain_path_inside_the_repository(string manifest)
    {
        var result = PlanParser.Parse(
            $"""
            schema: 1
            plan: p
            nodes:
              - id: n
                kind: consume
                repo: JasperFx/x
                package: x
                manifest: "{manifest}"
            """);

        result.Errors.ShouldContain(e => e.Contains($"manifest") && e.Contains("node 'n'"));
    }
}
