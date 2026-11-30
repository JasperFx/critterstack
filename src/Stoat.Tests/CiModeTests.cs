using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Wolverine;

namespace Stoat.Tests;

/// <summary>stoat#224: CI off on purpose, per repository. Nothing waits for checks, and only a card a person put on merge-on-green merges without them.</summary>
public class CiModeTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("ci-mode");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task turning_ci_off_reaches_the_repositorys_cards_and_runner_row_and_back_on_clears_them()
    {
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository("JasperFx/wolverine", null, null, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new DeclareRepositoryGate("JasperFx/wolverine", "CommitGate", "./build.sh CommitGate", null, null,
            "agent", "commit", Scope: "src/Http → dotnet test src/Http/Wolverine.Http.Tests"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("p", """
            schema: 1
            plan: p
            repos:
              wv: JasperFx/wolverine
            nodes:
              - id: fix
                kind: issue
                repo: wv
                issue: 5069
            """, "seed"), ct)).Succeeded.ShouldBeTrue();

        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetRepositoryCiMode("JasperFx/wolverine", true, "Actions queue", "jeremy"), ct)).EventsAppended.ShouldBe(1);
        var status = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["p"];

        var off = status.Nodes.Single().CiOff!;
        off.Reason.ShouldBe("Actions queue");
        off.GateCommand.ShouldBe("./build.sh CommitGate");
        off.Scope.ShouldBe("src/Http → dotnet test src/Http/Wolverine.Http.Tests");
        status.Runners!.Single(x => x.Repository == "JasperFx/wolverine").CiOff.ShouldNotBeNull();

        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetRepositoryCiMode("JasperFx/wolverine", true, "Actions queue", "jeremy"), ct)).EventsAppended.ShouldBe(0);
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetRepositoryCiMode("JasperFx/wolverine", false, null, "jeremy"), ct)).EventsAppended.ShouldBe(1);
        PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["p"].Nodes.Single().CiOff.ShouldBeNull();
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_turn_ci_off()
    {
        // A person's control: an agent able to turn CI off could have a merge-on-green PR merged with nothing run. Its only MCP twin
        // is the plan's live lead relaying a person's word (stoat#244).
        RelayedControls.OnlyTheLeadRelays(x => (x.StartsWith("set_") && x.EndsWith("_ci")) || x.Contains("ci_mode") || x.Contains("ci_off") || x.Contains("disable_ci"))
            .ShouldBe(["set_repository_ci"]);
    }
}
