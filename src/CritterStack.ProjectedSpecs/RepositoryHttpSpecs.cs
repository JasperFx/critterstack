using CritterStack.Security;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;
using CritterStack.Coordination.Repositories;
using Wolverine.Tracking;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The repository knowledge base and the repository lanes over REST. The REST surface is
/// read-only, so every repository here is arranged through the same commands the MCP tools send;
/// the decisions themselves are pinned in <c>RepositoryHandlerTests</c> and the join in
/// <c>RepositoryLanesTests</c>. This pins what the console sees on the wire.
/// </summary>
[BobcatFeature("Repository Http"), BobcatScenario]
public class RepositoryHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    // Deserialization targets, deliberately local: these pin the WIRE, not the server types.
    private record Dependency(string Repository, string? Reason);
    private record Note(string Markdown, string By);
    private record Gate(string Name, string Command, List<string> Composes, string? Description);
    private record Repository(
        string Slug, string Host, string? Description, string? DefaultBranch, List<string> Publishes,
        List<string> Consumes, List<string> CiWorkflows, List<Dependency> DependsOn, List<Note> Notes,
        string LastChangedBy, List<Gate>? Gates);

    private record LaneItem(string Plan, string Node, string Kind, string Status, bool Ready, string? Ref, string? ClaimedBy);
    private record Lane(string Slug, bool Registered, List<LaneItem> Working, List<LaneItem> Ready, List<LaneItem> Waiting, int Done);

    private sealed class LanesBody
    {
        public List<Lane> Lanes { get; set; } = [];
        public List<object> Unplaced { get; set; } = [];
    }

    private Task send(object command) => Host.InvokeMessageAndWaitAsync(command);

    private async Task plan(string slug, params NodeSpec[] nodes)
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest(slug, "Lanes", null,
                new Dictionary<string, string> { ["critterstack"] = "JasperFx/critterstack", ["bobcat"] = "JasperFx/bobcat" }, "spec"))
                .ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });

        foreach (var node in nodes)
        {
            await Host.Scenario(x =>
            {
                x.Post.Json(new PlanNodeRequest(node, "spec")).ToUrl($"/api/plans/{slug}/nodes");
                x.StatusCodeShouldBe(201);
            });
        }
    }

    [Fact]
    public async Task Every_registered_repository_is_listed_in_slug_order_and_an_archived_one_is_not()
    {
        // Given three registered repositories, one of them later archived
        await send(new RegisterRepository("JasperFx/wolverine", null, "Messaging", "agent-a"));
        await send(new RegisterRepository("JasperFx/marten", null, "Documents and events", "agent-a"));
        await send(new RegisterRepository("JasperFx/gone", null, null, "agent-a"));
        await send(new ArchiveRepository("JasperFx/gone", "agent-b"));

        // When anyone lists the repositories
        var all = await Host.GetAsJson<List<Repository>>("/api/repositories");

        // Then the two active ones are there, in slug order, and the archived one is not
        all!.Select(x => x.Slug).ShouldBe(["JasperFx/marten", "JasperFx/wolverine"]);

        // And each carries the host it defaulted to and the description it was registered with
        all[0].Host.ShouldBe("github.com");
        all[0].Description.ShouldBe("Documents and events");
    }

    private record MayCancelRepository(string Slug, List<string>? MayCancelChecks);

    [Fact]
    public async Task A_person_lets_a_check_end_cancelled_and_takes_it_back()
    {
        // Given a registered repository
        await send(new RegisterRepository("JasperFx/wolverine", null, "Messaging", "agent-a"));

        // When a person says a check may end cancelled or timed out, its name holding a slash and a wildcard
        await Host.Scenario(x =>
        {
            x.Post.Url("/api/repositories/JasperFx/wolverine/may-cancel?check=" + Uri.EscapeDataString("ci / test (*)") + "&by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });

        // Then the repository carries it
        (await Host.GetAsJson<List<MayCancelRepository>>("/api/repositories"))!.Single().MayCancelChecks.ShouldBe(["ci / test (*)"]);

        // And naming no check is refused
        await Host.Scenario(x =>
        {
            x.Post.Url("/api/repositories/JasperFx/wolverine/may-cancel?by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(400);
        });

        // When the person takes it back, it is gone
        await Host.Scenario(x =>
        {
            x.Delete.Url("/api/repositories/JasperFx/wolverine/may-cancel?check=" + Uri.EscapeDataString("ci / test (*)") + "&by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });
        (await Host.GetAsJson<List<MayCancelRepository>>("/api/repositories"))!.Single().MayCancelChecks.ShouldBeEmpty();
    }

    [Fact]
    public async Task Only_a_person_on_critterstacks_own_page_lets_a_check_end_cancelled()
    {
        // Given a registered repository
        await send(new RegisterRepository("JasperFx/wolverine", null, "Messaging", "agent-a"));

        // When an agent posts the decision itself, with no person header (critterstack#79)
        var refused = await Host.Scenario(x =>
        {
            x.Post.Url("/api/repositories/JasperFx/wolverine/may-cancel?check=CIRabbitMQ&by=agent-a");
            NoBody(x);
            x.StatusCodeShouldBe(403);
        });

        // Then it is refused, saying why, and the repository carries nothing
        (await refused.ReadAsTextAsync()).ShouldContain(LocalPersonRequest.Header);
        ((await Host.GetAsJson<List<MayCancelRepository>>("/api/repositories"))!.Single().MayCancelChecks ?? []).ShouldBeEmpty();

        // And taking one back without the header is refused too
        await Host.Scenario(x =>
        {
            x.Delete.Url("/api/repositories/JasperFx/wolverine/may-cancel?check=CIRabbitMQ&by=agent-a");
            NoBody(x);
            x.StatusCodeShouldBe(403);
        });
    }

    [Fact]
    public async Task Nothing_registered_lists_as_an_empty_array()
    {
        // When anyone lists the repositories of an empty store
        var all = await Host.GetAsJson<List<Repository>>("/api/repositories");

        // Then the answer is an empty list, not an error
        all.ShouldNotBeNull();
        all.ShouldBeEmpty();
    }

    [Fact]
    public async Task One_repository_reads_in_full_with_its_dependencies_sorted_and_its_notes_and_gates()
    {
        // Given a repository with every kind of fact on it
        await send(new RegisterRepository("JasperFx/wolverine", null, "Messaging", "agent-a"));
        await send(new DescribeRepository("JasperFx/wolverine", null, "main", "agent-a"));
        await send(new DeclareRepositoryPackage("JasperFx/wolverine", "WolverineFx", "publishes", "agent-a"));
        await send(new DeclareRepositoryPackage("JasperFx/wolverine", "Marten", "consumes", "agent-a"));
        await send(new DeclareRepositoryCi("JasperFx/wolverine", "build-and-test", "agent-a"));
        await send(new DeclareRepositoryDependency("JasperFx/wolverine", "JasperFx/marten", "consumes the store", "agent-a"));
        await send(new DeclareRepositoryDependency("JasperFx/wolverine", "JasperFx/jasperfx", null, "agent-a"));
        await send(new DeclareRepositoryGate("JasperFx/wolverine", "CommitGate", "./build.sh CommitGate", ["unit tests"], null, "agent-a"));
        await send(new AddRepositoryNote("JasperFx/wolverine", "Static codegen in CI.", "agent-b"));

        // When anyone asks for it by owner and name
        var repo = await Host.GetAsJson<Repository>("/api/repositories/JasperFx/wolverine");

        // Then every fact is on it
        repo!.Slug.ShouldBe("JasperFx/wolverine");
        repo.DefaultBranch.ShouldBe("main");
        repo.Publishes.ShouldBe(["WolverineFx"]);
        repo.Consumes.ShouldBe(["Marten"]);
        repo.CiWorkflows.ShouldBe(["build-and-test"]);
        repo.Gates!.ShouldHaveSingleItem().Command.ShouldBe("./build.sh CommitGate");

        // And its dependencies are sorted by repository, each with its reason
        repo.DependsOn.ShouldBe([new Dependency("JasperFx/jasperfx", null), new Dependency("JasperFx/marten", "consumes the store")]);

        // And the note says who wrote it, as does the record's last change
        repo.Notes.ShouldHaveSingleItem().ShouldBe(new Note("Static codegen in CI.", "agent-b"));
        repo.LastChangedBy.ShouldBe("agent-b");
    }

    [Fact]
    public async Task A_repository_nobody_registered_is_a_404()
    {
        // Given one registered repository
        await send(new RegisterRepository("JasperFx/wolverine", null, null, "agent-a"));

        // When anyone asks for one that was never registered
        // Then there is nothing to answer with
        await Host.Scenario(x =>
        {
            x.Get.Url("/api/repositories/JasperFx/nowhere");
            x.StatusCodeShouldBe(404);
        });
    }

    [Fact]
    public async Task An_archived_repository_is_a_404_though_its_stream_remains()
    {
        // Given a repository that was registered and then archived
        await send(new RegisterRepository("JasperFx/gone", null, null, "agent-a"));
        await send(new ArchiveRepository("JasperFx/gone", "agent-a"));

        // When anyone asks for it
        // Then it is not in the active set
        await Host.Scenario(x =>
        {
            x.Get.Url("/api/repositories/JasperFx/gone");
            x.StatusCodeShouldBe(404);
        });
    }

    [Fact]
    public async Task The_lanes_put_each_issue_in_its_repository_under_working_ready_or_waiting()
    {
        // Given a registered JasperFx/critterstack
        await send(new RegisterRepository("JasperFx/critterstack", null, null, "agent-a"));

        // And a plan with three issues in it: one to claim, one ready, one waiting on the first
        await plan("lanes",
            new NodeSpec { Id = "build", Kind = "issue", Repo = "critterstack", Issue = 74, DependsOn = [] },
            new NodeSpec { Id = "docs", Kind = "issue", Repo = "critterstack", Issue = 75, DependsOn = [] },
            new NodeSpec { Id = "polish", Kind = "issue", Repo = "critterstack", Issue = 76, DependsOn = ["build"] });

        // And an agent holds the first
        await Host.Scenario(x =>
        {
            x.Post.Json(new ClaimNodeRequest("agent-a")).ToUrl("/api/plans/lanes/nodes/build/claim");
            x.StatusCodeShouldBe(200);
        });

        // When anyone reads the lanes
        var lanes = await Host.GetAsJson<LanesBody>("/api/repositories/lanes");

        // Then JasperFx/critterstack has one lane, and it is the registered repository's
        var lane = lanes!.Lanes.ShouldHaveSingleItem();
        lane.Slug.ShouldBe("JasperFx/critterstack");
        lane.Registered.ShouldBeTrue();

        // And the claimed issue is being worked, by whoever holds it
        lane.Working.ShouldHaveSingleItem().Node.ShouldBe("build");
        lane.Working[0].ClaimedBy.ShouldBe("agent-a");
        lane.Working[0].Ref.ShouldBe("JasperFx/critterstack#74");

        // And the unblocked one is ready, and the one behind the claim is waiting
        lane.Ready.ShouldHaveSingleItem().Node.ShouldBe("docs");
        lane.Waiting.ShouldHaveSingleItem().Node.ShouldBe("polish");
        lane.Waiting[0].Ready.ShouldBeFalse();
        lane.Done.ShouldBe(0);

        // And no agent sits unplaced, since the spec host observes no sessions
        lanes.Unplaced.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_lane_exists_for_a_registered_repository_with_no_work_and_for_an_unregistered_one_with_work()
    {
        // Given JasperFx/marten registered with nothing planned for it
        await send(new RegisterRepository("JasperFx/marten", null, null, "agent-a"));

        // And a plan with one issue in JasperFx/bobcat, which nobody registered, and a plan-level gate
        await plan("lanes",
            new NodeSpec { Id = "fix", Kind = "issue", Repo = "bobcat", Issue = 9, DependsOn = [] },
            new NodeSpec { Id = "gate", Kind = "test-run-gate", DependsOn = [] });

        // When anyone reads the lanes
        var lanes = (await Host.GetAsJson<LanesBody>("/api/repositories/lanes"))!.Lanes;

        // Then both repositories have a lane, the busier one first
        lanes.Select(x => x.Slug).ShouldBe(["JasperFx/bobcat", "JasperFx/marten"]);

        // And the unregistered one says so, and carries its issue
        lanes[0].Registered.ShouldBeFalse();
        lanes[0].Ready.ShouldHaveSingleItem().Node.ShouldBe("fix");

        // And the registered one is an empty lane
        lanes[1].Registered.ShouldBeTrue();
        lanes[1].Working.ShouldBeEmpty();
        lanes[1].Ready.ShouldBeEmpty();
        lanes[1].Waiting.ShouldBeEmpty();

        // And the gate, which names no repository, is in no lane
        lanes.SelectMany(x => x.Ready.Concat(x.Waiting).Concat(x.Working)).ShouldNotContain(x => x.Node == "gate");
    }
}
