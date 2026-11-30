using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Gates;
using Stoat.Coordination.Leads;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Sessions;

namespace Stoat.Tests;

/// <summary>
/// stoat#256: accepting a gate's stale pass as it stands is a person's control, over REST, relayed over MCP only by the plan's live lead
/// (stoat#244). Against a real host: the evidence is appended the way <c>stoat gate exec</c> appends it.
/// </summary>
public class GateStalePassAcceptanceTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    private const string Plan = "train";
    private const string Lead = "lead-session";
    private const string LeadAgent = "net11-lead";
    private const string Person = "Jeremy D. Miller";

    private const string Document =
        """
        schema: 1
        plan: train
        nodes:
          - id: jfx-gate
            kind: test-run-gate
          - id: jfx-publish
            kind: person
            title: Publish JasperFx
            depends_on: [jfx-gate]
          - id: sign
            kind: person
        """;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("stale-pass");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, Document, "seed"), ct)).Succeeded.ShouldBeTrue();
        await _host.Recorder.RecordAsync(new AgentSessionObservation(Lead, "a session", "/code/jasperfx", "/code/jasperfx", "jasperfx", true,
            "main", 100, "2.1.238", "cli", SessionStates.Running, null, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [],
            DateTimeOffset.UtcNow), ct);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    /// <summary>One whole-gate run through the gate's own stream, as <c>stoat gate exec</c> records it.</summary>
    private async Task pass(bool dirty)
    {
        var run = Guid.NewGuid();
        (await _host.Bus.InvokeAsync<GateCommandResult>(
            new RecordGateRunStarted(Plan, "jfx-gate", run, null, "dotnet test", "abc1234def5678", dirty, "box"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished(Plan, "jfx-gate", run, 0), ct)).Succeeded.ShouldBeTrue();
    }

    private async Task<NodeStatusView> gate()
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find(Plan)!, await _host.Reader.LoadAsync(ct)).Nodes.Single(x => x.Id == "jfx-gate");

    private static HttpRequest asPerson()
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString($"?by={Uri.EscapeDataString(Person)}");
        return context.Request;
    }

    private Task<string> relay(string session = Lead, bool withdraw = false)
        => LeadRelayTools.AcceptStaleGatePass(_host.Bus, _host.Plans, _host.Reader, Plan, "jfx-gate", LeadAgent, session, Person, withdraw, ct);

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    private static int? status(IResult result) => (result as IStatusCodeHttpResult)?.StatusCode;

    [Fact]
    public async Task a_person_accepts_a_dirty_pass_as_it_stands_and_takes_it_back()
    {
        await pass(dirty: true);
        (await gate()).Status.ShouldBe("stale");

        status(await GateEndpoints.AcceptStale(Plan, "jfx-gate", asPerson(), _host.Bus, _host.Plans, _host.Reader)).ShouldBe(200);

        var accepted = await gate();
        accepted.Status.ShouldBe("done");
        accepted.StalePassAccepted!.By.ShouldBe(Person);

        var timeline = await PlanTimeline.LoadAsync(_host.Services.GetRequiredService<IDocumentSessionFactory>(), Plan,
            (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.Nodes, 50, ct);
        timeline.ShouldContain(x => x.Node == "jfx-gate" && x.Summary == "stale pass at abc1234 accepted as it stands" && x.By == Person);

        await GateEndpoints.WithdrawStaleAcceptance(Plan, "jfx-gate", asPerson(), _host.Bus);
        (await gate()).Status.ShouldBe("stale");
    }

    [Fact]
    public async Task a_gate_with_no_stale_pass_is_never_accepted_as_one()
    {
        await pass(dirty: false);

        status(await GateEndpoints.AcceptStale(Plan, "jfx-gate", asPerson(), _host.Bus, _host.Plans, _host.Reader)).ShouldBe(400);
        (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.StalePassAccepted.ShouldBeEmpty();

        // And only a gate's pass is ever accepted as it stands.
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new AcceptStaleGatePass(Plan, "sign", Person), ct)).Errors
            .ShouldContain("node 'sign' is a person node — only a test-run gate's pass is accepted as it stands");
    }

    [Fact]
    public async Task a_stale_pass_is_never_accepted_over_mcp_except_by_the_plans_live_lead_relaying_a_person()
    {
        await pass(dirty: true);

        parse(await relay()).GetProperty("errors")[0].GetString()!.ShouldContain("has no lead");
        (await gate()).Status.ShouldBe("stale");

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new TakePlanLead(Plan, Lead, LeadAgent), ct)).Succeeded.ShouldBeTrue();
        parse(await relay()).GetProperty("changed").GetBoolean().ShouldBeTrue();

        var accepted = (await gate()).StalePassAccepted!;
        (accepted.By, accepted.RelayedBy).ShouldBe((Person, LeadAgent));

        parse(await relay(withdraw: true)).GetProperty("changed").GetBoolean().ShouldBeTrue();
        (await gate()).Status.ShouldBe("stale");
    }
}
