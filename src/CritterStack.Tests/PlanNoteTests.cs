using System.Reflection;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// A person's note on a plan or a node — on the record, marked as their word, never moving status. Each
/// refusal has a test named for it.
/// </summary>
public class PlanNoteTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("notes");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private async Task<NodeStatusView> node(string id)
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("outbox")!, await _host.Reader.LoadAsync(ct)).Nodes.Single(x => x.Id == id);

    private const string Document =
        """
        schema: 1
        plan: outbox
        nodes:
          - id: fix
            kind: issue
            repo: JasperFx/wolverine
            issue: 5030
          - id: green
            kind: test-run-gate
            depends_on: [fix]
        """;

    private async Task seed() => (await send(new ImportPlan("outbox", Document, "seed"))).Succeeded.ShouldBeTrue();

    [Fact]
    public async Task a_note_never_changes_a_nodes_status_or_readiness()
    {
        await seed();
        var before = (await node("fix"), await node("green"));

        (await send(new AddPlanNote("outbox", "fix", "Merged by hand in JasperFx/wolverine#5041 — done.", null, "jeremy"))).EventsAppended.ShouldBe(1);

        var fix = await node("fix");
        var green = await node("green");
        (fix.Status, fix.Ready, green.Status, green.Ready).ShouldBe((before.Item1.Status, before.Item1.Ready, before.Item2.Status, before.Item2.Ready));
        fix.PersonNote.ShouldNotBeNull().Text.ShouldBe("Merged by hand in JasperFx/wolverine#5041 — done.");
        fix.PersonNote!.By.ShouldBe("jeremy");
        green.PersonNote.ShouldBeNull();
    }

    [Fact]
    public async Task the_card_shows_the_latest_note_and_a_plan_note_is_on_no_node()
    {
        await seed();
        await send(new AddPlanNote("outbox", "fix", "First.", null, "jeremy"));
        await send(new AddPlanNote("outbox", "fix", "Second.", ["https://github.com/JasperFx/wolverine/pull/5044"], "jeremy"));
        await send(new AddPlanNote("outbox", null, "Waiting on the RavenDB release outside the plan.", null, "jeremy"));

        var note = (await node("fix")).PersonNote!;
        note.Text.ShouldBe("Second.");
        note.Links.ShouldBe(["https://github.com/JasperFx/wolverine/pull/5044"]);
        (await _host.Plans.LoadAsync(ct)).Find("outbox")!.Document!.Notes.Count.ShouldBe(3);
    }

    [Theory]
    [InlineData("nowhere", "text", null, "has no node 'nowhere'")]
    [InlineData("fix", "  ", null, "a note needs some text")]
    [InlineData("fix", "text", "javascript:alert(1)", "is not an http(s) link")]
    public async Task a_note_about_nothing_or_saying_nothing_is_refused(string node, string text, string? link, string error)
    {
        await seed();

        var refused = await send(new AddPlanNote("outbox", node, text, link is null ? null : [link], "jeremy"));

        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldContain(error);
    }

    [Fact]
    public async Task a_note_is_on_the_activity_as_a_persons_word_and_never_in_the_export()
    {
        await seed();
        await send(new AddPlanNote("outbox", "fix", "That PR replaces this node's work.", ["https://github.com/JasperFx/wolverine/pull/5044"], "jeremy"));

        var plan = (await _host.Plans.LoadAsync(ct)).Find("outbox")!;
        var timeline = await PlanTimeline.LoadAsync(_host.Services.GetRequiredService<IDocumentSessionFactory>(), "outbox", plan.Document!.Nodes, 50, ct);
        var line = timeline.First(x => x.Source == "note");
        (line.Node, line.Summary, line.By, line.Provenance, line.Link).ShouldBe(
            ("fix", "That PR replaces this node's work.", "jeremy", "asserted", "https://github.com/JasperFx/wolverine/pull/5044"));

        // A person's word about the work, not the work's structure.
        var yaml = PlanParser.Export(plan.Document!);
        yaml.ShouldNotContain("replaces");
        (await send(new ImportPlan("outbox", yaml, "round-trip"))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public void a_note_over_mcp_is_only_ever_a_persons_word_relayed_by_the_live_lead()
    {
        // A person's channel: an agent's own notes ride its claim (report_node), and the lead relays a person's.
        typeof(PlanTools).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Select(x => x.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(x => x is not null)
            .ShouldNotContain(x => x!.Contains("plan_note") || x!.Contains("node_note"));
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("person_note")).ShouldBe(["add_person_note"]);
    }
}
