using System.Net;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;

namespace CritterStack.Tests;

/// <summary>A repository's own gates, proved on the commit they ran on, and standing in for CI once a person says so.</summary>
public class LocalGateTests
{
    private const string Head = "abc1234def5678";
    private static readonly DateTimeOffset Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private static RepositoryRecord repository(params RepositoryGate[] gates) => new() { Slug = "JasperFx/CritterWatch", Gates = [.. gates] };

    private static RepositoryGate commitGate(string? standsInBy = null, string? checkout = null)
        => new("CommitGate", "./build.sh CommitGate", [], null, RepositoryGateRoles.Commit, checkout, StandsInBy: standsInBy);

    private static GateEvidence ran(string commit = Head, bool dirty = false, int? exit = 0, string command = "./build.sh CommitGate")
    {
        var evidence = new GateEvidence { Id = "gate/p/n" };
        evidence.Runs["CommitGate"] = new GateRun(Guid.NewGuid(), "CommitGate", command, commit, dirty, "box", Now.AddMinutes(-30),
            exit is null ? null : Now, exit, Pid: 1);
        return evidence;
    }

    private static LocalGateView gate(GateEvidence? evidence, string? head = Head, RepositoryGate? declared = null)
        => LocalGates.For("p", "n", repository(declared ?? commitGate()), evidence, head, Now, null)!.Single();

    [Fact]
    public void a_pass_on_the_prs_head_is_a_pass()
    {
        var view = gate(ran());

        view.State.ShouldBe(LocalGateStates.Passed);
        view.Sentence.ShouldBe("CommitGate passed on abc1234");
        view.Rerun.ShouldBe("critterstack gate run p/n --step CommitGate");
    }

    [Fact]
    public void a_pass_on_an_earlier_commit_never_proves_the_prs_head()
    {
        var view = gate(ran(commit: "0000000aaaa"));

        view.State.ShouldBe(LocalGateStates.Stale);
        view.Reason.ShouldBe("it passed on 0000000, not on the PR's head abc1234");
    }

    [Fact]
    public void a_pass_on_an_uncommitted_tree_proves_no_commit()
    {
        gate(ran(dirty: true)).State.ShouldBe(LocalGateStates.Stale);
    }

    [Fact]
    public void a_pass_under_another_command_never_counts()
    {
        gate(ran(command: "./build.sh Compile")).State.ShouldBe(LocalGateStates.Mismatch);
    }

    [Fact]
    public void a_failed_run_says_why_and_one_nobody_ran_says_so()
    {
        gate(ran(exit: 1)).State.ShouldBe(LocalGateStates.Failed);
        gate(null).State.ShouldBe(LocalGateStates.NotRun);
    }

    [Fact]
    public void with_no_pr_yet_a_clean_pass_stands()
    {
        gate(ran(commit: "0000000aaaa"), head: null).State.ShouldBe(LocalGateStates.Passed);
    }

    [Fact]
    public void a_gate_with_no_role_is_only_on_the_record()
    {
        LocalGates.For("p", "n", repository(new RepositoryGate("Compile", "./build.sh Compile", [], null)), null, Head, Now, null).ShouldBeNull();
    }

    private static LocalGateView standing(GateEvidence? evidence) => gate(evidence, declared: commitGate(standsInBy: "jeremy"));

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_has_no_tool_that_makes_a_gate_stand_in_for_ci()
    {
        // merge-on-green trusts a stand-in, so its only MCP twin is the plan's live lead relaying a person's word.
        var tools = typeof(PlanTools).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance))
            .Where(x => x.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .ToList();

        tools.Where(x => x.Name.Contains("StandIn") || x.GetParameters().Any(p => p.Name!.Contains("stand", StringComparison.OrdinalIgnoreCase)))
            .ShouldAllBe(x => x.DeclaringType == typeof(CritterStack.Coordination.Leads.LeadRelayTools));
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("stand_in")).ShouldBe(["set_gate_stand_in"]);
    }
}

public class LocalGateRecordTests : IAsyncLifetime
{
    private const string Slug = "JasperFx/CritterWatch";
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("local-gates");
        await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository(Slug, null, null, "agent"), ct);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<RepositoryCommandResult> declare(string command = "./build.sh CommitGate", string? role = RepositoryGateRoles.Commit, string? checkout = null, string? description = null)
        => _host.Bus.InvokeAsync<RepositoryCommandResult>(new DeclareRepositoryGate(Slug, "CommitGate", command, null, description, "agent", role, checkout, TimeSpan.FromMinutes(40)), ct);

    private Task<RepositoryCommandResult> standIn(bool on = true, string name = "CommitGate")
        => _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetRepositoryGateStandIn(Slug, name, on, "jeremy"), ct);

    [Fact]
    public async Task a_gate_keeps_its_role_checkout_and_timeout()
    {
        var gate = (await declare(checkout: RepositoryGateCheckouts.Primary)).Repository!.Gates.Single();

        gate.Role.ShouldBe(RepositoryGateRoles.Commit);
        gate.Primary.ShouldBeTrue();
        gate.Timeout.ShouldBe(TimeSpan.FromMinutes(40));
    }

    [Theory]
    [InlineData("release", null)]
    [InlineData(null, "elsewhere")]
    public async Task an_unknown_role_or_checkout_is_refused(string? role, string? checkout)
    {
        (await declare(role: role, checkout: checkout)).Errors.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task a_person_lets_a_gate_stand_in_and_takes_it_back()
    {
        await declare();

        (await standIn()).Repository!.Gates.Single().StandsInBy.ShouldBe("jeremy");
        (await standIn(on: false)).Repository!.Gates.Single().StandsIn.ShouldBeFalse();
    }

    [Fact]
    public async Task an_agent_changing_a_gates_command_takes_the_stand_in_back()
    {
        await declare();
        await standIn();

        var gate = (await declare(command: "true")).Repository!.Gates.Single();

        gate.StandsIn.ShouldBeFalse();
    }

    [Fact]
    public async Task an_agent_moving_a_gate_out_of_the_primary_checkout_takes_the_stand_in_back()
    {
        await declare(checkout: RepositoryGateCheckouts.Primary);
        await standIn();

        (await declare()).Repository!.Gates.Single().StandsIn.ShouldBeFalse();
    }

    [Fact]
    public async Task rewording_a_gate_keeps_the_stand_in()
    {
        await declare();
        await standIn();

        (await declare(description: "13 suites")).Repository!.Gates.Single().StandsIn.ShouldBeTrue();
    }

    [Fact]
    public async Task a_gate_with_no_role_cannot_stand_in_because_nothing_would_run_it()
    {
        await declare(role: null);

        (await standIn()).Errors.Single().ShouldContain("has no role");
    }

    [Fact]
    public async Task an_undeclared_gate_cannot_stand_in()
    {
        (await standIn(name: "Nope")).Errors.Single().ShouldContain("declares no gate");
    }

    private const string Plan = """
        schema: 1
        plan: gated
        repos:
          cw: JasperFx/CritterWatch
        nodes:
          - id: work
            kind: issue
            repo: cw
            issue: 12
          - id: ship
            kind: publish
            package: CritterStack.Thing
            bump: fix
        """;

    private Task<GateCommandResult> started(string node, string? step)
        => _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted("gated", node, Guid.NewGuid(), step, "./build.sh CommitGate", "abc1234", false, "box"), ct);

    [Fact]
    public async Task an_issue_node_takes_a_run_of_its_repositorys_gate_and_shows_it()
    {
        await declare();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("gated", Plan, "seed"), ct)).Succeeded.ShouldBeTrue();
        var run = Guid.NewGuid();

        (await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted("gated", "work", run, "CommitGate", "./build.sh CommitGate", "abc1234", false, "box"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished("gated", "work", run, 0), ct)).Succeeded.ShouldBeTrue();

        var status = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["gated"];
        var gate = status.Nodes.Single(x => x.Id == "work").LocalGates!.Single();
        gate.State.ShouldBe(LocalGateStates.Passed);
        gate.Commit.ShouldBe("abc1234");
        status.Nodes.Single(x => x.Id == "ship").LocalGates.ShouldBeNull();
    }

    [Fact]
    public async Task a_run_on_an_issue_names_its_gate_and_other_kinds_take_none()
    {
        await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("gated", Plan, "seed"), ct);

        (await started("work", null)).Errors.Single().ShouldContain("names the repository gate");
        (await started("ship", "CommitGate")).Errors.Single().ShouldContain("only a test-run gate takes run evidence");
    }

    [Fact]
    public async Task an_agents_word_on_an_issue_is_never_gate_evidence()
    {
        await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("gated", Plan, "seed"), ct);

        (await _host.Bus.InvokeAsync<GateCommandResult>(new AssertGateResult("gated", "work", true, "agent", "it passed"), ct))
            .Errors.Single().ShouldContain("only a test-run gate");
    }
}

/// <summary><c>critterstack gate run</c> on an issue node: its repository's gates, with the rule about the primary checkout.</summary>
public class GateRunOnAnIssueTests
{
    private const string Yaml = """
        schema: 1
        plan: epic
        repos:
          cw: JasperFx/CritterWatch
        nodes:
          - id: work
            kind: issue
            repo: cw
            issue: 12
        """;

    private static string gates(params object[] gates) => JsonSerializer.Serialize(new { nodes = new[] { new { id = "work", localGates = gates } } });

    private static object gate(string name, string run, string role = "commit", bool primary = false)
        => new { name, command = run, role, primary, standsIn = false, state = "not-run", rerun = "" };

    private sealed class FakeCritterStack(string status) : HttpMessageHandler
    {
        public List<string> Steps { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/export", StringComparison.Ordinal) ? Yaml : status)
                };
            }

            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
            if (body.TryGetProperty("step", out var step)) lock (Steps) Steps.Add(step.GetString()!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private sealed class Checkout : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "critterstack-gate-run", Guid.NewGuid().ToString("N"));

        public Checkout(bool worktree = false)
        {
            Directory.CreateDirectory(Root);
            if (worktree)
            {
                File.WriteAllText(Path.Combine(Root, ".git"), "gitdir: /nowhere\n");
                return;
            }

            Directory.CreateDirectory(Path.Combine(Root, ".git"));
            File.WriteAllText(Path.Combine(Root, ".git", "config"), "[remote \"origin\"]\n\turl = https://github.com/JasperFx/CritterWatch.git\n");
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static async Task<(int Exit, string Log, FakeCritterStack critterstack)> runAsync(string status, string directory, params string[] only)
    {
        var critterstack = new FakeCritterStack(status);
        using var http = new HttpClient(critterstack) { BaseAddress = new Uri("http://localhost:5526/") };
        var log = new StringWriter();
        var exit = await GateRunCommand.RunAsync(new GateRunCommand.Options("epic", "work", 1, only, "http://localhost:5525"),
            http, directory, log, new StringWriter());
        return (exit, log.ToString(), critterstack);
    }

    [Fact]
    public async Task it_runs_what_a_worker_owes_and_nothing_else()
    {
        using var checkout = new Checkout();

        var (exit, _, critterstack) = await runAsync(gates(gate("CommitGate", "true"), gate("PushGate", "false", "push", primary: true)), checkout.Root);

        exit.ShouldBe(0);
        critterstack.Steps.ShouldBe(["CommitGate"]);
    }

    [Fact]
    public async Task a_gate_that_needs_the_primary_checkout_is_refused_from_a_worktree()
    {
        using var worktree = new Checkout(worktree: true);

        var (exit, log, critterstack) = await runAsync(gates(gate("PushGate", "true", "push", primary: true)), worktree.Root, "PushGate");

        exit.ShouldBe(2);
        log.ShouldContain("runs only from the repository's primary checkout");
        critterstack.Steps.ShouldBeEmpty();
    }

    [Fact]
    public async Task it_runs_from_the_primary_checkout_when_named()
    {
        using var checkout = new Checkout();

        var (exit, _, critterstack) = await runAsync(gates(gate("PushGate", "true", "push", primary: true)), checkout.Root, "PushGate");

        exit.ShouldBe(0);
        critterstack.Steps.ShouldBe(["PushGate"]);
    }

    [Fact]
    public async Task a_repository_with_no_gate_says_so()
    {
        using var checkout = new Checkout();

        var (exit, log, _) = await runAsync(gates(), checkout.Root);

        exit.ShouldBe(2);
        log.ShouldContain("declares no gate with a role");
    }
}
