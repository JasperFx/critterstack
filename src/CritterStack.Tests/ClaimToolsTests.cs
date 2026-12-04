using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;

namespace CritterStack.Tests;

/// <summary>
/// The MCP tool surface over the real coordination store: observations recorded through the
/// store, claims decided by the handlers, the tools only relaying. The plan and the feed are
/// files in a throwaway directory; the store is a throwaway SQLite file.
/// </summary>
public class ClaimToolsTests : IAsyncLifetime
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "critterstack-claim-tools-tests", Guid.NewGuid().ToString("N"));

    private CritterStackHost _host = null!;
    private NuGetFeeds _feeds = null!;

    private string _feedPath => Path.Combine(_root, "feed");

    public async ValueTask InitializeAsync()
    {
        var plansPath = Path.Combine(_root, "plans");
        Directory.CreateDirectory(plansPath);
        Directory.CreateDirectory(_feedPath);
        File.WriteAllText(Path.Combine(plansPath, "epic.yaml"),
            """
            schema: 1
            plan: epic
            repos:
              bobcat: JasperFx/bobcat
            nodes:
              - id: first
                kind: issue
                repo: bobcat
                issue: 1
              - id: second
                kind: issue
                repo: bobcat
                issue: 2
                depends_on: [first]
            """);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["CritterStack:Feeds:local:Path"] = _feedPath })
            .Build();
        _feeds = new NuGetFeeds(configuration, new NoHttpFactory());

        // The plan file is imported into the store by the fixture — the plan is a stream, the file
        // was only how it was authored.
        _host = await CritterStackHost.StartAsync("claim-tools", plansPath: plansPath);
    }

    private sealed class NoHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("no HTTP in this test");
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_root, recursive: true); }
        catch { }
    }

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task observeIssue(int number, string state)
        => _host.Recorder.RecordAsync(new GitHubObservation(
            $"JasperFx/bobcat#{number}", "issue", state, "t", [], [], [], false, DateTimeOffset.UtcNow), ct);

    private async Task<PlanStatusView> status()
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("epic")!, await _host.Reader.LoadAsync(ct));

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task ready_work_carries_who_already_holds_it()
    {
        await observeIssue(1, "open");
        await observeIssue(2, "open");

        parse(await PlanTools.ClaimNode(_host.Plans, _host.Reader, _host.Bus, "epic", "first", "agent-a", cancellationToken: ct))
            .GetProperty("claimed").GetBoolean().ShouldBeTrue();

        var ready = parse(await PlanTools.NextReadyNodes(_host.Plans, _host.Reader, cancellationToken: ct));
        ready.GetArrayLength().ShouldBe(1);
        ready[0].GetProperty("node").GetProperty("id").GetString().ShouldBe("first");
        ready[0].GetProperty("node").GetProperty("claimedBy").GetString().ShouldBe("agent-a");
        ready[0].GetProperty("node").GetProperty("status").GetString().ShouldBe("claimed");

        parse(await PlanTools.NextReadyNodes(_host.Plans, _host.Reader, "nope", ct))
            .GetProperty("error").GetString().ShouldContain("no valid plan 'nope'");
    }

    [Fact]
    public async Task the_claim_report_release_arc_through_the_tools()
    {
        await observeIssue(1, "open");

        var claimed = parse(await PlanTools.ClaimNode(_host.Plans, _host.Reader, _host.Bus, "epic", "first", "agent-a", cancellationToken: ct));
        claimed.GetProperty("claimed").GetBoolean().ShouldBeTrue();
        claimed.GetProperty("node").GetProperty("claimedBy").GetString().ShouldBe("agent-a");
        claimed.TryGetProperty("readyWarning", out var warning).ShouldBeTrue();
        warning.ValueKind.ShouldBe(JsonValueKind.Null);

        (await status()).Nodes.Single(x => x.Id == "first").Status.ShouldBe("claimed");

        // Someone else is told who has it.
        var refused = parse(await PlanTools.ClaimNode(_host.Plans, _host.Reader, _host.Bus, "epic", "first", "agent-b", cancellationToken: ct));
        refused.GetProperty("claimed").GetBoolean().ShouldBeFalse();
        refused.GetProperty("heldBy").GetString().ShouldBe("agent-a");

        parse(await PlanTools.ReportNode(_host.Bus, "epic", "first", "agent-a", "reproduced; fixing", cancellationToken: ct))
            .GetProperty("reported").GetBoolean().ShouldBeTrue();
        (await status()).Nodes.Single(x => x.Id == "first").Note.ShouldBe("reproduced; fixing");

        parse(await PlanTools.ReportNode(_host.Bus, "epic", "first", "agent-b", "nope", cancellationToken: ct))
            .GetProperty("error").GetString().ShouldContain("no live claim");

        parse(await PlanTools.ReleaseNode(_host.Bus, "epic", "first", "agent-a", cancellationToken: ct))
            .GetProperty("released").GetBoolean().ShouldBeTrue();
        (await status()).Nodes.Single(x => x.Id == "first").ClaimedBy.ShouldBeNull();
    }

    [Fact]
    public async Task done_nodes_refuse_claims_and_blocked_ones_warn()
    {
        await observeIssue(1, "closed");
        await observeIssue(2, "open");

        parse(await PlanTools.ClaimNode(_host.Plans, _host.Reader, _host.Bus, "epic", "first", "agent-a", cancellationToken: ct))
            .GetProperty("error").GetString().ShouldContain("already done");

        // Claiming ahead of readiness is allowed — deliberately — but flagged.
        await observeIssue(1, "open");
        parse(await PlanTools.ClaimNode(_host.Plans, _host.Reader, _host.Bus, "epic", "second", "agent-a", cancellationToken: ct))
            .GetProperty("readyWarning").GetString().ShouldContain("not ready");
    }

    [Fact]
    public async Task await_dependencies_returns_when_the_upstream_closes()
    {
        await observeIssue(1, "open");
        await observeIssue(2, "open");

        var pending = PlanTools.AwaitDependencies(
            _host.Plans, _host.Reader, _host.Signal, "epic", "second", timeoutSeconds: 30, cancellationToken: ct);

        // The dependency completes while the downstream agent is parked.
        await Task.Delay(400, ct);
        await observeIssue(1, "closed");

        var result = parse(await pending);
        result.GetProperty("outcome").GetString().ShouldBe("ready");
        result.GetProperty("node").GetProperty("id").GetString().ShouldBe("second");
    }

    [Fact]
    public async Task await_dependencies_times_out_naming_the_blockers()
    {
        await observeIssue(1, "open");
        await observeIssue(2, "open");

        var result = parse(await PlanTools.AwaitDependencies(
            _host.Plans, _host.Reader, _host.Signal, "epic", "second", timeoutSeconds: 1, cancellationToken: ct));

        result.GetProperty("outcome").GetString().ShouldBe("timeout");
        result.GetProperty("blockedOn")[0].GetProperty("id").GetString().ShouldBe("first");
    }

    [Fact]
    public async Task await_package_version_observes_an_already_published_version()
    {
        File.WriteAllText(Path.Combine(_feedPath, "JasperFx.Events.Sqlite.1.2.0.nupkg"), "");

        var result = parse(await PlanTools.AwaitPackageVersion(
            _feeds, _host.Recorder, _host.Signal, "local", "JasperFx.Events.Sqlite", "1.0.0", cancellationToken: ct));

        result.GetProperty("outcome").GetString().ShouldBe("observed");
        result.GetProperty("version").GetString().ShouldBe("1.2.0");

        // The await doubled as an observation — the store learned too.
        (await _host.Reader.LoadAsync(ct)).NuGet.Find("local", "JasperFx.Events.Sqlite")!.Versions.ShouldContain("1.2.0");
    }

    [Fact]
    public async Task await_package_version_times_out_with_the_latest_it_saw()
    {
        File.WriteAllText(Path.Combine(_feedPath, "JasperFx.Events.Sqlite.1.2.0.nupkg"), "");

        var result = parse(await PlanTools.AwaitPackageVersion(
            _feeds, _host.Recorder, _host.Signal, "local", "JasperFx.Events.Sqlite", "2.0.0", timeoutSeconds: 1, cancellationToken: ct));

        result.GetProperty("outcome").GetString().ShouldBe("timeout");
        result.GetProperty("latest").GetString().ShouldBe("1.2.0");
    }

    [Fact]
    public async Task await_package_version_guards_its_inputs()
    {
        parse(await PlanTools.AwaitPackageVersion(_feeds, _host.Recorder, _host.Signal, "local", "X", "garbage", cancellationToken: ct))
            .GetProperty("error").GetString().ShouldContain("not a parseable package version");

        parse(await PlanTools.AwaitPackageVersion(_feeds, _host.Recorder, _host.Signal, "nobody", "X", "1.0.0", cancellationToken: ct))
            .GetProperty("error").GetString().ShouldContain("feed 'nobody' is not configured");
    }
}
