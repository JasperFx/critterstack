using System.Text;
using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Leads;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Sessions;

namespace Stoat.Tests;

/// <summary>
/// stoat#244: a person's controls have MCP twins that only the plan's declared, live lead may call, each recorded as the person's
/// decision with the lead beside it. Each refusal has a test named for it.
/// </summary>
public class LeadRelayTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("lead-relay");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, Document, "seed"), ct)).Succeeded.ShouldBeTrue();
        await session(Lead, SessionStates.Running);
        await session(Worker, SessionStates.Running);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Plan = "train";
    private const string Lead = "lead-session";
    private const string Worker = "worker-session";
    private const string LeadAgent = "net11-lead";
    private const string Person = "Jeremy D. Miller";

    private const string Document =
        """
        schema: 1
        plan: train
        repos:
          wv: JasperFx/wolverine
        nodes:
          - id: fix
            kind: issue
            repo: wv
            issue: 5069
          - id: gate
            kind: test-run-gate
          - id: sign
            kind: person
        """;

    private Task<bool> session(string id, string state)
        => _host.Recorder.RecordAsync(new AgentSessionObservation(id, "a session", "/code/wolverine", "/code/wolverine", "wolverine", true,
            "main", 100, "2.1.238", "cli", state, state == SessionStates.Stopped ? StopCauses.EndedIdle : null,
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [], DateTimeOffset.UtcNow), ct);

    private async Task takeLead()
        => (await _host.Bus.InvokeAsync<PlanCommandResult>(new TakePlanLead(Plan, Lead, LeadAgent), ct)).Succeeded.ShouldBeTrue();

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    private Task<string> approve(string session = Lead, string agent = LeadAgent, string relayFor = Person, string node = "fix")
        => LeadRelayTools.ApproveForAgents(_host.Bus, _host.Plans, _host.Reader, Plan, [node], agent, session, relayFor, cancellationToken: ct);

    private async Task<PlanDocument> document() => (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!;

    private static string firstError(string json) => parse(json).GetProperty("errors")[0].GetString()!;

    [Fact]
    public async Task a_live_lead_relays_a_persons_go_ahead_recorded_as_theirs_with_the_lead_beside_it()
    {
        await takeLead();

        parse(await approve()).GetProperty("approved").EnumerateArray().Select(x => x.GetString()).ShouldBe(["fix"]);

        var approval = (await document()).AgentApprovals["fix"];
        approval.By.ShouldBe(Person);
        approval.RelayedBy.ShouldBe(LeadAgent);
    }

    [Fact]
    public async Task the_timeline_names_the_person_and_the_lead_that_relayed_it()
    {
        await takeLead();
        await approve();

        var timeline = await PlanTimeline.LoadAsync(_host.Services.GetRequiredService<IDocumentSessionFactory>(), Plan, (await document()).Nodes, 50, ct);
        var line = timeline.Single(x => x.Node == "fix" && x.Summary.StartsWith("approved for agents"));

        line.By.ShouldBe(Person);
        line.RelayedBy.ShouldBe(LeadAgent);
        line.Summary.ShouldBe("approved for agents, relayed by net11-lead");
    }

    [Fact]
    public async Task a_person_doing_it_themselves_is_never_said_to_be_relayed()
    {
        await _host.Bus.InvokeAsync<PlanCommandResult>(new ApproveNodeForAgents(Plan, "fix", Person), ct);

        (await document()).AgentApprovals["fix"].RelayedBy.ShouldBeNull();
        var timeline = await PlanTimeline.LoadAsync(_host.Services.GetRequiredService<IDocumentSessionFactory>(), Plan, (await document()).Nodes, 50, ct);
        timeline.Single(x => x.Node == "fix" && x.Summary.StartsWith("approved")).Summary.ShouldBe("approved for agents");
    }

    [Fact]
    public async Task a_lead_whose_session_is_gone_can_never_relay_a_decision()
    {
        await takeLead();
        await session(Lead, SessionStates.Stopped);

        firstError(await approve()).ShouldContain("does not see session lead-session alive");
        (await document()).AgentApprovals.ShouldBeEmpty();
    }

    [Fact]
    public async Task an_agent_that_is_not_the_plans_live_lead_can_never_relay_a_decision()
    {
        // No lead at all: nobody relays.
        firstError(await approve(Worker, "worker")).ShouldContain("has no lead");

        // A lead, and someone else: still refused.
        await takeLead();
        firstError(await approve(Worker, "worker")).ShouldContain("is led by net11-lead");
        firstError(await LeadRelayTools.SetMergePolicy(_host.Bus, _host.Plans, _host.Reader, Plan, "fix", "merge-on-green", "worker", Worker, Person,
            ct)).ShouldContain("is led by net11-lead");

        (await document()).AgentApprovals.ShouldBeEmpty();
        (await document()).FindNode("fix")!.Merge.ShouldNotBe(MergePolicy.MergeOnGreen);
    }

    [Fact]
    public async Task a_lead_never_relays_a_decision_on_a_node_it_holds_itself()
    {
        // A worker still cannot approve or merge its own node, and a lead holding a claim is that node's worker.
        await takeLead();
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor(Plan, "fix"), Plan, "fix", LeadAgent, NodeClaim.DefaultLease, Lead), ct))
            .Succeeded.ShouldBeTrue();

        firstError(await approve()).ShouldContain("you hold the claim on 'train/fix'");
        firstError(await LeadRelayTools.SetMergePolicy(_host.Bus, _host.Plans, _host.Reader, Plan, "fix", "merge-on-green", LeadAgent, Lead, Person, ct))
            .ShouldContain("you hold the claim");
        firstError(await LeadRelayTools.AcceptPartial(_host.Bus, _host.Plans, _host.Reader, Plan, "fix", LeadAgent, Lead, Person, cancellationToken: ct))
            .ShouldContain("you hold the claim");
    }

    [Fact]
    public async Task a_relay_never_goes_unsigned_or_signed_by_the_lead_itself()
    {
        await takeLead();

        firstError(await approve(relayFor: "")).ShouldContain("name the person whose decision this is in relayFor");
        firstError(await approve(relayFor: LeadAgent)).ShouldContain("not you");
    }

    [Fact]
    public async Task every_relayed_control_records_the_person_and_the_lead_on_its_event()
    {
        await takeLead();
        var bus = _host.Bus;
        var plans = _host.Plans;
        var reader = _host.Reader;

        string[] answers =
        [
            await approve(),
            await LeadRelayTools.SetMergePolicy(bus, plans, reader, Plan, "fix", "merge-on-green", LeadAgent, Lead, Person, ct),
            await LeadRelayTools.SetMachineUse(bus, plans, reader, Plan, "fix", LeadAgent, Lead, Person, heavy: true, cancellationToken: ct),
            await LeadRelayTools.ExpediteNode(bus, plans, reader, Plan, "fix", LeadAgent, Lead, Person, cancellationToken: ct),
            await LeadRelayTools.MarkForCloud(bus, plans, reader, Plan, "fix", LeadAgent, Lead, Person, cancellationToken: ct),
            await LeadRelayTools.AcceptPartial(bus, plans, reader, Plan, "fix", LeadAgent, Lead, Person, cancellationToken: ct),
            await LeadRelayTools.ReverifyGate(bus, plans, reader, Plan, "gate", LeadAgent, Lead, Person, ct),
            await LeadRelayTools.AllowAssertedResults(bus, plans, reader, Plan, "gate", LeadAgent, Lead, Person, cancellationToken: ct),
            await LeadRelayTools.MarkPersonNodeDone(bus, plans, reader, Plan, "sign", LeadAgent, Lead, Person, cancellationToken: ct),
            await LeadRelayTools.SetAgentCap(bus, plans, reader, Plan, LeadAgent, Lead, Person, cap: 2, cancellationToken: ct),
            await LeadRelayTools.SetRealizeIssues(bus, plans, reader, Plan, true, LeadAgent, Lead, Person, ct),
            await LeadRelayTools.AddPersonNote(bus, plans, reader, Plan, "merged #5069's sibling by hand", LeadAgent, Lead, Person, node: "fix",
                cancellationToken: ct),
            await LeadRelayTools.ExpediteNode(bus, plans, reader, Plan, "fix", LeadAgent, Lead, Person, withdraw: true, cancellationToken: ct),
            await LeadRelayTools.ApproveForAgents(bus, plans, reader, Plan, ["fix"], LeadAgent, Lead, Person, withdraw: true, cancellationToken: ct)
        ];
        answers.ShouldAllBe(x => !x.Contains("\"error\""));

        await using var query = _host.Services.GetRequiredService<IDocumentSessionFactory>().QuerySession();
        var relayed = (await query.Events.FetchStreamAsync(PlanRecord.KeyFor(Plan), token: ct))
            .Select(x => x.Data).OfType<IRelayedDecision>().ToList();

        relayed.Count.ShouldBe(answers.Length);
        relayed.ShouldAllBe(x => x.By == Person && x.RelayedBy == LeadAgent);
    }

    [Fact]
    public async Task a_lead_relays_a_repositorys_controls_only_for_a_repository_its_plan_works_in()
    {
        await takeLead();
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository("JasperFx/wolverine", null, null, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository("JasperFx/marten", null, null, "agent"), ct)).Succeeded.ShouldBeTrue();

        parse(await LeadRelayTools.SetRepositoryCi(_host.Bus, _host.Plans, _host.Reader, Plan, "JasperFx/wolverine", true, LeadAgent, Lead, Person,
            "Actions queue", ct)).GetProperty("changed").GetBoolean().ShouldBeTrue();
        var off = (await _host.Repositories.LoadAsync(ct)).Find("JasperFx/wolverine")!.CiOff!;
        (off.By, off.RelayedBy).ShouldBe((Person, LeadAgent));

        firstError(await LeadRelayTools.SetRepositoryCi(_host.Bus, _host.Plans, _host.Reader, Plan, "JasperFx/marten", true, LeadAgent, Lead, Person,
            cancellationToken: ct)).ShouldContain("names no node in JasperFx/marten");
        (await _host.Repositories.LoadAsync(ct)).Find("JasperFx/marten")!.CiOff.ShouldBeNull();
    }

    [Fact]
    public async Task a_lead_relays_a_machine_hold_recorded_as_the_persons()
    {
        await takeLead();

        parse(await LeadRelayTools.SetSessionLimit(_host.Bus, _host.Plans, _host.Reader, Plan, LeadAgent, Lead, Person, limit: 0, reason: "PushGate",
            cancellationToken: ct)).GetProperty("changed").GetBoolean().ShouldBeTrue();

        var hold = (await _host.Reader.LoadAsync(ct)).SessionLimits.All.Single(x => x.Scope == SessionLimit.Machine);
        (hold.Limit, hold.By, hold.RelayedBy).ShouldBe((0, Person, LeadAgent));
    }

    [Fact]
    public void no_relay_ever_reaches_a_run_plan_worker()
    {
        var relays = RelayedControls.Tools().Where(x => x.Type == typeof(LeadRelayTools)).Select(x => x.Name).ToList();

        relays.Count.ShouldBe(18);
        relays.ShouldAllBe(x => !McpProfiles.WorkerTools.Contains(x));
        RelayedControls.OnlyTheLeadRelays(relays.Contains).Count.ShouldBe(relays.Count);
    }

    // ------------------------------------------------------------------- gotcha 17: one convention for `by`

    private static HttpRequest request(string query, string? json)
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString(query);
        if (json is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = bytes.Length;
            context.Request.Body = new MemoryStream(bytes);
        }

        return context.Request;
    }

    [Theory]
    [InlineData("?by=jeremy", null, "jeremy")]
    [InlineData("", """{"by":"Jeremy D. Miller"}""", "Jeremy D. Miller")]
    [InlineData("?by=jeremy", """{"by":"someone else"}""", "jeremy")]
    [InlineData("", null, "stoat-ui")]
    [InlineData("", "not json", "stoat-ui")]
    public async Task a_persons_name_is_read_from_the_query_string_or_a_json_body(string query, string? json, string by)
    {
        (await PersonWord.ReadAsync(request(query, json))).By.ShouldBe(by);
    }
}
