using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.NuGet;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace Stoat.Tests;

public class PackagePinsTests
{
    private const string CentralProps =
        """
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="JasperFx" Version="2.37.0" />
            <PackageVersion Include="WolverineFx.Http" Version="6.24.2" />
          </ItemGroup>
        </Project>
        """;

    [Fact]
    public void the_query_asks_for_both_conventional_locations()
    {
        var query = PackagePins.BuildQuery("JasperFx", "bobcat");

        query.ShouldContain("HEAD:Directory.Packages.props");
        query.ShouldContain("HEAD:src/Directory.Packages.props");
    }

    [Fact]
    public void parses_present_blobs_and_skips_absent_ones()
    {
        var files = PackagePins.ParseResponse(
            """
            { "data": { "repository": {
                "root": null,
                "src": { "text": "<Project />" }
            } } }
            """);

        files.ShouldBe([("src/Directory.Packages.props", "<Project />")]);
    }

    [Fact]
    public void finds_a_pin_case_insensitively()
    {
        var files = new[] { ("src/Directory.Packages.props", CentralProps) };

        PackagePins.FindPin(files, "jasperfx").ShouldBe(("2.37.0", "src/Directory.Packages.props"));
        PackagePins.FindPin(files, "Nope.Package").ShouldBe((null, null));
    }

    [Fact]
    public void the_first_file_in_precedence_order_wins()
    {
        var files = new[]
        {
            ("Directory.Packages.props", """<Project><ItemGroup><PackageVersion Include="X" Version="1.0.0" /></ItemGroup></Project>"""),
            ("src/Directory.Packages.props", """<Project><ItemGroup><PackageVersion Include="X" Version="2.0.0" /></ItemGroup></Project>""")
        };

        PackagePins.FindPin(files, "X").Version.ShouldBe("1.0.0");
    }

    [Fact]
    public void a_file_that_will_not_parse_defines_nothing()
    {
        var files = new[]
        {
            ("Directory.Packages.props", "<Project><broken"),
            ("src/Directory.Packages.props", """<Project><ItemGroup><PackageReference Include="X" Version="3.0.0" /></ItemGroup></Project>""")
        };

        PackagePins.FindPin(files, "X").Version.ShouldBe("3.0.0");
    }

    // ------------------------------------------------------------- stoat#156: a branch, and a checkout on disk

    [Fact]
    public void the_query_reads_a_named_branchs_head_instead_of_the_default()
    {
        var query = PackagePins.BuildQuery("JasperFx", "wolverine", ["src/Wolverine/Wolverine.csproj"], "net11");

        query.ShouldContain("net11:Directory.Packages.props");
        query.ShouldContain("net11:src/Directory.Packages.props");
        query.ShouldContain("net11:src/Wolverine/Wolverine.csproj");
        query.ShouldNotContain("HEAD:");
    }

    [Fact]
    public void a_branch_query_asks_whether_the_branch_exists_and_what_the_default_is_called()
    {
        var query = PackagePins.BuildQuery("JasperFx", "marten", branch: "net11");
        query.ShouldContain("branchRef: ref(qualifiedName: \"refs/heads/net11\") { name }");
        query.ShouldContain("defaultBranchRef { name }");

        // The default branch's query asks neither: there is nothing to fall back from.
        PackagePins.BuildQuery("JasperFx", "marten").ShouldNotContain("branchRef");
    }

    [Fact]
    public void a_missing_branch_is_only_what_github_says_is_missing()
    {
        PackagePins.ParseBranch("""{ "data": { "repository": { "branchRef": null, "defaultBranchRef": { "name": "main" } } } }""")
            .ShouldBe((false, "main"));
        PackagePins.ParseBranch("""{ "data": { "repository": { "branchRef": { "name": "net11" }, "defaultBranchRef": { "name": "master" } } } }""")
            .ShouldBe((true, "master"));
        // A response that does not answer the question never claims the branch is missing.
        PackagePins.ParseBranch("""{ "data": { "repository": { "root": null } } }""").ShouldBe((true, null));
    }

    [Fact]
    public void files_read_from_a_checkout_are_the_same_shape_as_the_wires()
    {
        var checkout = Path.Combine(Path.GetTempPath(), "stoat-pin-checkout", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(checkout, "src"));
            File.WriteAllText(Path.Combine(checkout, "src", "Directory.Packages.props"), CentralProps);
            File.WriteAllText(Path.Combine(checkout, "src", "package.json"), """{ "dependencies": { "@jasperfx/x": "^1.0.0" } }""");

            var files = PackagePins.ReadFiles(checkout, ["src/package.json", "src/missing.csproj"]);

            // The conventional root file is absent, the src one present, the manifests by their repo-relative path.
            files.Select(x => x.Path).ShouldBe(["src/Directory.Packages.props", "src/package.json"]);
            PackagePins.FindPin(files, "JasperFx").ShouldBe(("2.37.0", "src/Directory.Packages.props"));
            PackagePins.FindPinIn(files, "src/package.json", "@jasperfx/x").ShouldBe(("1.0.0", "src/package.json"));
            PackagePins.FindPinIn(files, "src/missing.csproj", "JasperFx").ShouldBe((null, null));
        }
        finally
        {
            Directory.Delete(checkout, recursive: true);
        }
    }

    [Fact]
    public void a_pin_on_a_branch_is_its_own_fact()
    {
        var cache = new PackagePinCache();
        var at = DateTimeOffset.UtcNow;
        cache.Upsert(new PackagePin("JasperFx/wolverine", "JasperFx", "2.37.0", "Directory.Packages.props", at)).ShouldBeTrue();
        cache.Upsert(new PackagePin("JasperFx/wolverine", "JasperFx", "3.0.0", "Directory.Packages.props", at, "net11")).ShouldBeTrue();

        cache.Find("JasperFx/wolverine", "JasperFx")!.Version.ShouldBe("2.37.0");
        cache.Find("JasperFx/wolverine", "JasperFx", "net11")!.Version.ShouldBe("3.0.0");
        cache.Find("JasperFx/wolverine", "JasperFx", "net12").ShouldBeNull();

        // The same version read from the integration worktree instead of GitHub is news: the detail names where.
        cache.Upsert(new PackagePin("JasperFx/wolverine", "JasperFx", "3.0.0", "Directory.Packages.props", at, "net11", "/w/wolverine-net11-integration")).ShouldBeTrue();
        cache.Upsert(new PackagePin("JasperFx/wolverine", "JasperFx", "3.0.0", "Directory.Packages.props", at, "net11", "/w/wolverine-net11-integration")).ShouldBeFalse();
    }
}

public class ConsumeStatusTests
{
    private static RegisteredPlan plan(string yaml)
    {
        var result = PlanParser.Parse(yaml);
        result.Errors.ShouldBeEmpty();
        return new RegisteredPlan("test", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);
    }

    private const string Train =
        """
        schema: 1
        plan: train
        nodes:
          - id: ship
            kind: publish
            package: JasperFx.Events.Sqlite
            feed: local
            bump: minor
          - id: take
            kind: consume
            repo: JasperFx/bobcat
            package: JasperFx.Events.Sqlite
            depends_on: [ship]
        """;

    private static ObservationStores stores(
        string? pinnedVersion, string[]? feedVersions = null, string? baseline = "2.37.0", bool pinObserved = true)
    {
        var pins = new PackagePinCache();
        if (pinObserved)
        {
            pins.Upsert(new PackagePin(
                "JasperFx/bobcat", "JasperFx.Events.Sqlite", pinnedVersion,
                pinnedVersion is null ? null : "src/Directory.Packages.props", DateTimeOffset.UtcNow));
        }

        var nuGet = new NuGetStatusCache();
        if (feedVersions is not null)
        {
            nuGet.Upsert(new NuGetObservation("local", "JasperFx.Events.Sqlite", feedVersions, null, DateTimeOffset.UtcNow));
        }

        var baselines = new PublishBaselines();
        if (baseline is not null) baselines.Capture("test", "ship", baseline);

        return ObservationStores.Empty() with { Pins = pins, NuGet = nuGet, Baselines = baselines };
    }

    [Fact]
    public void done_means_the_pin_caught_up_to_what_was_actually_published()
    {
        // The feed shows the minor bump shipped; the repo pinned exactly it.
        var view = PlanStatus.For(plan(Train), stores("2.38.0", feedVersions: ["2.37.0", "2.38.0"]));

        var take = view.Nodes.Single(x => x.Id == "take");
        take.Status.ShouldBe("done");
        take.Detail.ShouldBe("pinned 2.38.0 (published 2.38.0)");
    }

    [Fact]
    public void a_stale_pin_waits_and_names_both_sides()
    {
        var view = PlanStatus.For(plan(Train), stores("2.37.0", feedVersions: ["2.37.0", "2.38.0"]));

        var take = view.Nodes.Single(x => x.Id == "take");
        take.Status.ShouldBe("waiting");
        take.Detail.ShouldBe("2.38.0 has shipped: bump this pin (pinned 2.37.0)");
        take.Ready.ShouldBeTrue(); // the publish is done — updating the pin IS the ready work
    }

    [Fact]
    public void an_unpinned_package_is_the_upgrade_not_yet_made()
    {
        var view = PlanStatus.For(plan(Train), stores(null, feedVersions: ["2.37.0", "2.38.0"]));

        var take = view.Nodes.Single(x => x.Id == "take");
        take.Status.ShouldBe("waiting");
        take.Detail.ShouldBe("2.38.0 has shipped: bump this pin (pinned nothing)");
    }

    [Fact]
    public void waits_without_a_target_while_the_upstream_publish_is_not_done()
    {
        var view = PlanStatus.For(plan(Train), stores("2.37.0", feedVersions: ["2.37.0"]));

        var take = view.Nodes.Single(x => x.Id == "take");
        take.Status.ShouldBe("waiting");
        take.Detail.ShouldContain("upstream publish not observed done yet");
        take.Ready.ShouldBeFalse(); // blocked behind the publish node
    }

    [Fact]
    public void no_pin_observation_yet_is_unknown()
    {
        var view = PlanStatus.For(plan(Train), stores(null, pinObserved: false));

        view.Nodes.Single(x => x.Id == "take").Status.ShouldBe("unknown");
    }

    [Fact]
    public void a_consume_without_any_publish_upstream_says_so()
    {
        var lonely = plan(
            """
            schema: 1
            plan: train
            nodes:
              - id: take
                kind: consume
                repo: JasperFx/bobcat
                package: JasperFx.Events.Sqlite
            """);

        var view = PlanStatus.For(lonely, stores("2.37.0"));

        var take = view.Nodes.Single();
        take.Status.ShouldBe("unknown");
        take.Detail.ShouldContain("no upstream publish node");
    }

    // ------------------------------------------------------------- stoat#156: the pin read from a branch

    private const string BranchTrain =
        """
        schema: 1
        plan: train
        repos:
          bobcat:
            repo: JasperFx/bobcat
            branch: net11
        nodes:
          - id: ship
            kind: publish
            package: JasperFx.Events.Sqlite
            feed: local
            bump: minor
          - id: take
            kind: consume
            repo: bobcat
            package: JasperFx.Events.Sqlite
            depends_on: [ship]
        """;

    private static ObservationStores branchStores(PackagePin? pin)
    {
        var pins = new PackagePinCache();
        if (pin is not null) pins.Upsert(pin);
        var nuGet = new NuGetStatusCache();
        nuGet.Upsert(new NuGetObservation("local", "JasperFx.Events.Sqlite", ["2.37.0", "2.38.0"], null, DateTimeOffset.UtcNow));
        var baselines = new PublishBaselines();
        baselines.Capture("test", "ship", "2.37.0");
        return ObservationStores.Empty() with { Pins = pins, NuGet = nuGet, Baselines = baselines };
    }

    [Fact]
    public void a_node_reading_a_branch_waits_on_that_branchs_pin_and_the_detail_says_which()
    {
        var pin = new PackagePin("JasperFx/bobcat", "JasperFx.Events.Sqlite", "2.37.0", "src/Directory.Packages.props", DateTimeOffset.UtcNow, "net11");
        var take = PlanStatus.For(plan(BranchTrain), branchStores(pin)).Nodes.Single(x => x.Id == "take");

        take.Status.ShouldBe("waiting");
        take.Detail.ShouldBe("2.38.0 has shipped: bump this pin (pinned 2.37.0 on net11)");
    }

    [Fact]
    public void a_default_branch_pin_never_answers_for_a_node_reading_another_branch()
    {
        // main may well pin 2.38.0 already (or not): it is not what this node asked about.
        var onMain = new PackagePin("JasperFx/bobcat", "JasperFx.Events.Sqlite", "2.38.0", "src/Directory.Packages.props", DateTimeOffset.UtcNow);
        PlanStatus.For(plan(BranchTrain), branchStores(onMain)).Nodes.Single(x => x.Id == "take").Status.ShouldBe("unknown");
    }

    [Fact]
    public void a_pin_read_from_the_integration_worktree_names_the_path()
    {
        var pin = new PackagePin("JasperFx/bobcat", "JasperFx.Events.Sqlite", "2.38.0", "src/Directory.Packages.props", DateTimeOffset.UtcNow,
            "net11", "/code/bobcat-train-integration");
        var take = PlanStatus.For(plan(BranchTrain), branchStores(pin)).Nodes.Single(x => x.Id == "take");

        take.Status.ShouldBe("done");
        take.Detail.ShouldBe("pinned 2.38.0 in /code/bobcat-train-integration on net11 (published 2.38.0)");
    }

    // Decided 2026-10-22: a plan's integration branch implies the pin branch, falling back while a repository lacks it.
    private const string ImpliedTrain =
        """
        schema: 1
        plan: train
        branch: net11
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: ship
            kind: publish
            package: JasperFx.Events.Sqlite
            feed: local
            bump: minor
          - id: take
            kind: consume
            repo: bobcat
            package: JasperFx.Events.Sqlite
            depends_on: [ship]
        """;

    private static PackagePin fallback(string? version, string? source = "src/Directory.Packages.props")
        => new("JasperFx/bobcat", "JasperFx.Events.Sqlite", version, source, DateTimeOffset.UtcNow, "net11", null, "main");

    [Fact]
    public void the_integration_branch_is_read_by_implication()
    {
        var pin = new PackagePin("JasperFx/bobcat", "JasperFx.Events.Sqlite", "2.38.0", "src/Directory.Packages.props", DateTimeOffset.UtcNow, "net11");
        var take = PlanStatus.For(plan(ImpliedTrain), branchStores(pin)).Nodes.Single(x => x.Id == "take");

        take.Status.ShouldBe("done");
        take.Detail.ShouldBe("pinned 2.38.0 on net11 (published 2.38.0)");
    }

    [Fact]
    public void an_integration_branch_not_cut_yet_reads_the_default_branch_and_says_so()
    {
        var take = PlanStatus.For(plan(ImpliedTrain), branchStores(fallback("2.37.0"))).Nodes.Single(x => x.Id == "take");

        take.Status.ShouldBe("waiting");
        take.Detail.ShouldBe("2.38.0 has shipped: bump this pin (pinned 2.37.0 on main (integration branch net11 not created in JasperFx/bobcat yet))");
    }

    [Fact]
    public void a_default_branch_that_already_caught_up_is_done_through_the_fallback()
    {
        var take = PlanStatus.For(plan(ImpliedTrain), branchStores(fallback("2.38.0"))).Nodes.Single(x => x.Id == "take");

        take.Status.ShouldBe("done");
        take.Detail.ShouldBe("pinned 2.38.0 on main (integration branch net11 not created in JasperFx/bobcat yet) (published 2.38.0)");
    }

    [Fact]
    public void a_named_branch_that_does_not_exist_never_borrows_the_default_branchs_pin()
    {
        // The repo NAMES net11, so the same fallback observation reads as nothing there, as it always did.
        var take = PlanStatus.For(plan(BranchTrain), branchStores(fallback("2.38.0"))).Nodes.Single(x => x.Id == "take");

        take.Status.ShouldBe("waiting");
        take.Detail.ShouldBe("2.38.0 has shipped: bump this pin (pinned nothing on net11)");

        var withManifest = plan(BranchTrain.Replace("package: JasperFx.Events.Sqlite\n    depends_on", "package: JasperFx.Events.Sqlite\n    manifest: src/Bobcat/Bobcat.csproj\n    depends_on"));
        var named = PlanStatus.For(withManifest, branchStores(fallback("2.38.0", "src/Bobcat/Bobcat.csproj"))).Nodes.Single(x => x.Id == "take");
        named.Status.ShouldBe("missing");
        named.Detail.ShouldBe("src/Bobcat/Bobcat.csproj not found on net11 of JasperFx/bobcat");
    }

    [Fact]
    public void a_manifest_missing_from_the_fallback_says_both_branches()
    {
        var withManifest = plan(ImpliedTrain.Replace("package: JasperFx.Events.Sqlite\n    depends_on", "package: JasperFx.Events.Sqlite\n    manifest: src/Bobcat/Bobcat.csproj\n    depends_on"));
        var take = PlanStatus.For(withManifest, branchStores(fallback(null, null))).Nodes.Single(x => x.Id == "take");

        take.Status.ShouldBe("missing");
        take.Detail.ShouldBe("src/Bobcat/Bobcat.csproj not found on main of JasperFx/bobcat (integration branch net11 not created there yet)");
    }

    [Fact]
    public void a_manifest_missing_from_the_branch_says_where_it_looked()
    {
        var withManifest = plan(BranchTrain.Replace("package: JasperFx.Events.Sqlite\n    depends_on", "package: JasperFx.Events.Sqlite\n    manifest: src/Bobcat/Bobcat.csproj\n    depends_on"));
        var pin = new PackagePin("JasperFx/bobcat", "JasperFx.Events.Sqlite", null, null, DateTimeOffset.UtcNow, "net11");

        var take = PlanStatus.For(withManifest, branchStores(pin)).Nodes.Single(x => x.Id == "take");

        take.Status.ShouldBe("missing");
        take.Detail.ShouldBe("src/Bobcat/Bobcat.csproj not found on net11 of JasperFx/bobcat");
    }
}

public class PinSweepTests : IDisposable
{
    private readonly string _plansPath =
        Path.Combine(Path.GetTempPath(), "bobcat-pin-sweep-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_plansPath, recursive: true); }
        catch { }
    }

    private sealed class FakeClient : Stoat.Coordination.GitHub.IGitHubQueryClient
    {
        public List<string> Queries { get; } = [];

        public Task<string> PostQueryAsync(string query, CancellationToken ct)
        {
            Queries.Add(query);

            // The pin query asks for blobs; the issue query asks for issueOrPullRequest.
            return Task.FromResult(query.Contains("issueOrPullRequest")
                ? """{ "data": { "repository": {} } }"""
                : """
                  { "data": { "repository": {
                      "root": null,
                      "src": { "text": "<Project><ItemGroup><PackageVersion Include=\"JasperFx.Events.Sqlite\" Version=\"2.37.0\" /></ItemGroup></Project>" }
                  } } }
                  """);
        }
    }

    [Fact]
    public async Task the_sweep_observes_pins_for_consume_nodes()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"),
            """
            schema: 1
            plan: pins
            nodes:
              - id: take
                kind: consume
                repo: JasperFx/bobcat
                package: JasperFx.Events.Sqlite
            """);

        var registry = new PlanRegistry(_plansPath);
        var pins = new PackagePinCache();
        var client = new FakeClient();
        var poller = new GitHubPoller(
            new FixedPlanReader(registry), new InMemoryObservationRecorder(ObservationStores.Empty() with { Pins = pins }),
            client, NullLogger<GitHubPoller>.Instance);

        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(1);

        var pin = pins.Find("JasperFx/bobcat", "JasperFx.Events.Sqlite")!;
        pin.Version.ShouldBe("2.37.0");
        pin.Source.ShouldBe("src/Directory.Packages.props");

        // No bound issues in this plan — only the pin query went out.
        client.Queries.Single().ShouldContain("HEAD:Directory.Packages.props");

        // Same answer, no change.
        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    // ------------------------------------------------------------- stoat#156: a branch, and a worktree on this machine

    private const string BranchPlan =
        """
        schema: 1
        plan: pins
        repos:
          bobcat:
            repo: JasperFx/bobcat
            branch: net11
        nodes:
          - id: take
            kind: consume
            repo: bobcat
            package: JasperFx.Events.Sqlite
        """;

    [Fact]
    public async Task the_sweep_reads_a_declared_branch_from_github()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"), BranchPlan);

        var pins = new PackagePinCache();
        var client = new FakeClient();
        var poller = new GitHubPoller(
            new FixedPlanReader(new PlanRegistry(_plansPath)), new InMemoryObservationRecorder(ObservationStores.Empty() with { Pins = pins }),
            client, NullLogger<GitHubPoller>.Instance);

        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(1);

        client.Queries.Single().ShouldContain("net11:Directory.Packages.props");
        var pin = pins.Find("JasperFx/bobcat", "JasperFx.Events.Sqlite", "net11")!;
        pin.Version.ShouldBe("2.37.0");
        pin.Branch.ShouldBe("net11");
        pin.Worktree.ShouldBeNull();
        // Nothing was observed about the default branch: nobody asked.
        pins.Find("JasperFx/bobcat", "JasperFx.Events.Sqlite").ShouldBeNull();
    }

    [Fact]
    public async Task a_run_plan_on_this_machine_owning_the_branchs_worktree_is_where_the_pin_is_read()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"), BranchPlan);

        // The integration worktree run-plan prepared for 'net11', with the pin already moved there and pushed nowhere.
        var worktree = Path.Combine(_plansPath, "bobcat-pins-integration");
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, "Directory.Packages.props"),
            """<Project><ItemGroup><PackageVersion Include="JasperFx.Events.Sqlite" Version="2.38.0" /></ItemGroup></Project>""");

        var runners = new Stoat.Coordination.PlanRunners.PlanRunnerRegistry(gone: _ => false);
        runners.Register(new Stoat.Coordination.PlanRunners.PlanRunnerRegistration(
            "pins-1", "pins", Path.Combine(_plansPath, "bobcat"), "JasperFx/bobcat", Environment.MachineName, Environment.ProcessId, false));
        runners.Report("pins-1", new Stoat.Coordination.PlanRunners.PlanRunnerStatus("waiting", [], [],
            Integration: new Stoat.Coordination.PlanRunners.IntegrationCheckout("net11", worktree)));
        using var cancel = new CancellationTokenSource();
        var stream = runners.Stream("pins-1", null, TimeSpan.FromSeconds(5), cancel.Token).GetAsyncEnumerator();
        var connected = stream.MoveNextAsync();

        var pins = new PackagePinCache();
        var client = new FakeClient();
        var poller = new GitHubPoller(
            new FixedPlanReader(new PlanRegistry(_plansPath)), new InMemoryObservationRecorder(ObservationStores.Empty() with { Pins = pins }),
            client, NullLogger<GitHubPoller>.Instance, runners: runners);

        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(1);

        // Read from disk: GitHub was never asked, and the pin says where it came from.
        client.Queries.ShouldBeEmpty();
        var pin = pins.Find("JasperFx/bobcat", "JasperFx.Events.Sqlite", "net11")!;
        pin.Version.ShouldBe("2.38.0");
        pin.Source.ShouldBe("Directory.Packages.props");
        pin.Worktree.ShouldBe(worktree);

        // The runner goes away: the next sweep is GitHub's branch again, and the move is news because the place changed.
        await cancel.CancelAsync();
        (await connected).ShouldBeFalse();
        await stream.DisposeAsync();

        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        client.Queries.Single().ShouldContain("net11:Directory.Packages.props");
        var fromGitHub = pins.Find("JasperFx/bobcat", "JasperFx.Events.Sqlite", "net11")!;
        fromGitHub.Version.ShouldBe("2.37.0");
        fromGitHub.Worktree.ShouldBeNull();
    }

    /// <summary>GitHub for a repository whose default branch pins 2.37.0 and whose net11, when it exists, pins 2.38.0.</summary>
    private sealed class BranchAwareClient(bool branchExists) : Stoat.Coordination.GitHub.IGitHubQueryClient
    {
        public List<string> Queries { get; } = [];

        public Task<string> PostQueryAsync(string query, CancellationToken ct)
        {
            Queries.Add(query);
            var onBranch = query.Contains("net11:");
            var version = onBranch ? "2.38.0" : "2.37.0";
            var files = onBranch && !branchExists
                ? "\"root\": null, \"src\": null"
                : $$"""
                  "root": null,
                  "src": { "text": "<Project><ItemGroup><PackageVersion Include=\"JasperFx.Events.Sqlite\" Version=\"{{version}}\" /></ItemGroup></Project>" }
                  """;
            var branchFacts = onBranch
                ? $", \"branchRef\": {(branchExists ? "{ \"name\": \"net11\" }" : "null")}, \"defaultBranchRef\": {{ \"name\": \"main\" }}"
                : "";
            return Task.FromResult($$"""{ "data": { "repository": { {{files}}{{branchFacts}} } } }""");
        }
    }

    private const string ImpliedPlan =
        """
        schema: 1
        plan: pins
        branch: net11
        nodes:
          - id: take
            kind: consume
            repo: JasperFx/bobcat
            package: JasperFx.Events.Sqlite
        """;

    private async Task<(PackagePinCache Pins, BranchAwareClient Client, GitHubPoller Poller)> sweep(string yaml, bool branchExists)
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"), yaml);
        var pins = new PackagePinCache();
        var client = new BranchAwareClient(branchExists);
        var poller = new GitHubPoller(
            new FixedPlanReader(new PlanRegistry(_plansPath)), new InMemoryObservationRecorder(ObservationStores.Empty() with { Pins = pins }),
            client, NullLogger<GitHubPoller>.Instance);
        await poller.SweepAsync(TestContext.Current.CancellationToken);
        return (pins, client, poller);
    }

    [Fact]
    public async Task an_implied_integration_branch_is_read_when_the_repository_has_it()
    {
        var (pins, client, _) = await sweep(ImpliedPlan, branchExists: true);

        client.Queries.Single().ShouldContain("net11:Directory.Packages.props");
        var pin = pins.Find("JasperFx/bobcat", "JasperFx.Events.Sqlite", "net11")!;
        pin.Version.ShouldBe("2.38.0");
        pin.FellBackTo.ShouldBeNull();
    }

    [Fact]
    public async Task an_implied_integration_branch_not_cut_yet_falls_back_to_the_default_branch()
    {
        var (pins, client, poller) = await sweep(ImpliedPlan, branchExists: false);

        // Asked for net11, told it is not there, read HEAD instead: two queries.
        client.Queries.Count.ShouldBe(2);
        client.Queries[1].ShouldContain("HEAD:Directory.Packages.props");
        var pin = pins.Find("JasperFx/bobcat", "JasperFx.Events.Sqlite", "net11")!;
        pin.Version.ShouldBe("2.37.0");
        pin.FellBackTo.ShouldBe("main");
        pin.Where.ShouldBe(" on main (integration branch net11 not created in JasperFx/bobcat yet)");

        // Nothing moved: no news.
        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task a_named_branch_that_does_not_exist_is_never_read_from_the_default()
    {
        var (pins, client, _) = await sweep(BranchPlan, branchExists: false);

        client.Queries.Single().ShouldContain("net11:Directory.Packages.props");
        var pin = pins.Find("JasperFx/bobcat", "JasperFx.Events.Sqlite", "net11")!;
        pin.Version.ShouldBeNull();
        pin.Source.ShouldBeNull();
        pin.FellBackTo.ShouldBeNull();
    }

    [Fact]
    public async Task a_runner_in_another_repository_or_on_another_branch_is_not_where_the_pin_is_read()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"), BranchPlan);
        var worktree = Path.Combine(_plansPath, "elsewhere-integration");
        Directory.CreateDirectory(worktree);

        var runners = new Stoat.Coordination.PlanRunners.PlanRunnerRegistry(gone: _ => false);
        runners.Register(new Stoat.Coordination.PlanRunners.PlanRunnerRegistration(
            "other-1", "pins", Path.Combine(_plansPath, "wolverine"), "JasperFx/wolverine", Environment.MachineName, Environment.ProcessId, false));
        runners.Report("other-1", new Stoat.Coordination.PlanRunners.PlanRunnerStatus("waiting", [], [],
            Integration: new Stoat.Coordination.PlanRunners.IntegrationCheckout("net11", worktree)));
        runners.Register(new Stoat.Coordination.PlanRunners.PlanRunnerRegistration(
            "other-2", "pins", Path.Combine(_plansPath, "bobcat"), "JasperFx/bobcat", Environment.MachineName, Environment.ProcessId, false));
        runners.Report("other-2", new Stoat.Coordination.PlanRunners.PlanRunnerStatus("waiting", [], [],
            Integration: new Stoat.Coordination.PlanRunners.IntegrationCheckout("net12", worktree)));
        using var cancel = new CancellationTokenSource();
        var streams = new[] { "other-1", "other-2" }.Select(x => runners.Stream(x, null, TimeSpan.FromSeconds(5), cancel.Token).GetAsyncEnumerator()).ToList();
        var waiting = streams.Select(x => x.MoveNextAsync()).ToList();

        GitHubPoller.IntegrationWorktreeFor(runners, "JasperFx/bobcat", "net11").ShouldBeNull();

        await cancel.CancelAsync();
        foreach (var (stream, moved) in streams.Zip(waiting))
        {
            (await moved).ShouldBeFalse();
            await stream.DisposeAsync();
        }
    }
}
