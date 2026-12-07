using System.Text;
using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Leads;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// A person's controls have MCP twins that only the plan's declared, live lead may call, each recorded as the person's
/// decision with the lead beside it. Each refusal has a test named for it.
/// </summary>
public class LeadRelayTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("lead-relay");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, Document, "seed"), ct)).Succeeded.ShouldBeTrue();
        _host.Services.GetRequiredService<LeadPresence>().Heard(Lead, DateTimeOffset.UtcNow);
        _host.Services.GetRequiredService<LeadPresence>().Heard(Worker, DateTimeOffset.UtcNow);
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

    private async Task takeLead()
        => (await _host.Bus.InvokeAsync<PlanCommandResult>(new TakePlanLead(Plan, Lead, LeadAgent), ct)).Succeeded.ShouldBeTrue();

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    /// <summary>The relay these tests make: a person's merge-on-green on a node (the go-ahead was, until critterstack#41).</summary>
    private Task<string> relay(string session = Lead, string agent = LeadAgent, string relayFor = Person, string node = "fix")
        => LeadRelayTools.SetMergePolicy(_host.Bus, _host.Plans, _host.Reader, Plan, node, "merge-on-green", agent, session, relayFor, ct);

    private async Task<bool> relayed() => (await document()).FindNode("fix")!.Merge == MergePolicy.MergeOnGreen;

    private async Task<NodeMergePolicyChanged> lastMergeChange()
    {
        await using var query = _host.Services.GetRequiredService<IDocumentSessionFactory>().QuerySession();
        return (await query.Events.FetchStreamAsync(PlanRecord.KeyFor(Plan), token: ct)).Select(x => x.Data).OfType<NodeMergePolicyChanged>().Last();
    }

    private async Task<PlanDocument> document() => (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!;

    private static string firstError(string json) => parse(json).GetProperty("errors")[0].GetString()!;

    [Fact]
    public async Task a_live_lead_relays_a_persons_decision_recorded_as_theirs_with_the_lead_beside_it()
    {
        await takeLead();

        parse(await relay()).TryGetProperty("error", out _).ShouldBeFalse();

        (await relayed()).ShouldBeTrue();
        var change = await lastMergeChange();
        change.By.ShouldBe(Person);
        change.RelayedBy.ShouldBe(LeadAgent);
    }

    [Fact]
    public async Task the_timeline_names_the_person_and_the_lead_that_relayed_it()
    {
        await takeLead();
        await relay();

        var timeline = await PlanTimeline.LoadAsync(_host.Services.GetRequiredService<IDocumentSessionFactory>(), Plan, (await document()).Nodes, 50, ct);
        var line = timeline.Single(x => x.Node == "fix" && x.Summary.StartsWith("merge policy now"));

        line.By.ShouldBe(Person);
        line.RelayedBy.ShouldBe(LeadAgent);
        line.Summary.ShouldBe("merge policy now merge-on-green, relayed by net11-lead");
    }

    [Fact]
    public async Task a_person_doing_it_themselves_is_never_said_to_be_relayed()
    {
        await _host.Bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy(Plan, "fix", "merge-on-green", Person), ct);

        (await lastMergeChange()).RelayedBy.ShouldBeNull();
        var timeline = await PlanTimeline.LoadAsync(_host.Services.GetRequiredService<IDocumentSessionFactory>(), Plan, (await document()).Nodes, 50, ct);
        timeline.Single(x => x.Node == "fix" && x.Summary.StartsWith("merge policy")).Summary.ShouldBe("merge policy now merge-on-green");
    }

    /// <summary>The session probe saw the session in <paramref name="state"/> just now.</summary>
    private Task<bool> session(string id, string state)
        => _host.Recorder.RecordAsync(new AgentSessionObservation(id, "a session", "/code/wolverine", "/code/wolverine", "wolverine", true,
            "main", 100, "2.1.238", "cli", state, state == SessionStates.Stopped ? StopCauses.EndedIdle : null,
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [], DateTimeOffset.UtcNow), ct);

    [Fact]
    public async Task a_lead_whose_session_is_gone_can_never_relay_a_decision()
    {
        // Restored with session observation (critterstack#17). The relay is itself a call from the lead, so it is heard; the probe
        // seeing its session stopped still refuses it, since the probe's word wins where it has one.
        await takeLead();
        await session(Lead, SessionStates.Stopped);

        firstError(await relay()).ShouldContain("neither sees session lead-session alive");
        (await relayed()).ShouldBeFalse();
    }

    [Fact]
    public async Task a_lead_not_heard_from_lately_can_never_relay_a_decision()
    {
        await takeLead();
        var leads = _host.Services.GetRequiredService<LeadPresence>();
        leads.Heard(Lead, DateTimeOffset.UtcNow - LeadPresence.Window - TimeSpan.FromMinutes(1));

        var stores = await _host.Reader.LoadAsync(ct);
        LeadRelay.WhyNot(await document(), Plan, LeadAgent, Lead, Person, ["fix"], stores, DateTimeOffset.UtcNow)
            .ShouldNotBeNull().ShouldContain("nor has heard from it lately");

        // Its relay is itself a call from the lead, so it is heard and the relay stands.
        parse(await relay()).TryGetProperty("error", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task an_agent_that_is_not_the_plans_live_lead_can_never_relay_a_decision()
    {
        // No lead at all: nobody relays.
        firstError(await relay(Worker, "worker")).ShouldContain("has no lead");

        // A lead, and someone else: still refused.
        await takeLead();
        firstError(await relay(Worker, "worker")).ShouldContain("is led by net11-lead");
        firstError(await LeadRelayTools.SetMergePolicy(_host.Bus, _host.Plans, _host.Reader, Plan, "fix", "merge-on-green", "worker", Worker, Person,
            ct)).ShouldContain("is led by net11-lead");

        (await relayed()).ShouldBeFalse();
        (await document()).FindNode("fix")!.Merge.ShouldNotBe(MergePolicy.MergeOnGreen);
    }

    [Fact]
    public async Task a_lead_never_relays_a_decision_on_a_node_it_holds_itself()
    {
        // A worker still cannot merge or accept its own node, and a lead holding a claim is that node's worker.
        await takeLead();
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor(Plan, "fix"), Plan, "fix", LeadAgent, NodeClaim.DefaultLease, Lead), ct))
            .Succeeded.ShouldBeTrue();

        firstError(await relay()).ShouldContain("you hold the claim on 'train/fix'");
        firstError(await LeadRelayTools.SetMergePolicy(_host.Bus, _host.Plans, _host.Reader, Plan, "fix", "merge-on-green", LeadAgent, Lead, Person, ct))
            .ShouldContain("you hold the claim");
        firstError(await LeadRelayTools.AcceptPartial(_host.Bus, _host.Plans, _host.Reader, Plan, "fix", LeadAgent, Lead, Person, cancellationToken: ct))
            .ShouldContain("you hold the claim");
    }

    [Fact]
    public async Task a_relay_never_goes_unsigned_or_signed_by_the_lead_itself()
    {
        await takeLead();

        firstError(await relay(relayFor: "")).ShouldContain("name the person whose decision this is in relayFor");
        firstError(await relay(relayFor: LeadAgent)).ShouldContain("not you");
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
            await LeadRelayTools.SetMergePolicy(bus, plans, reader, Plan, "fix", "merge-on-green", LeadAgent, Lead, Person, ct),
            await LeadRelayTools.AcceptPartial(bus, plans, reader, Plan, "fix", LeadAgent, Lead, Person, cancellationToken: ct),
            await LeadRelayTools.ReverifyGate(bus, plans, reader, Plan, "gate", LeadAgent, Lead, Person, ct),
            await LeadRelayTools.AllowAssertedResults(bus, plans, reader, Plan, "gate", LeadAgent, Lead, Person, cancellationToken: ct),
            await LeadRelayTools.MarkPersonNodeDone(bus, plans, reader, Plan, "sign", LeadAgent, Lead, Person, cancellationToken: ct),
            await LeadRelayTools.AddPersonNote(bus, plans, reader, Plan, "merged #5069's sibling by hand", LeadAgent, Lead, Person, node: "fix",
                cancellationToken: ct)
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
    public void every_relay_names_the_person_and_the_leads_session()
    {
        var relays = RelayedControls.Tools().Where(x => x.Type == typeof(LeadRelayTools)).Select(x => x.Name).ToList();

        relays.Count.ShouldBe(12);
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
    [InlineData("", null, "critterstack-ui")]
    [InlineData("", "not json", "critterstack-ui")]
    public async Task a_persons_name_is_read_from_the_query_string_or_a_json_body(string query, string? json, string by)
    {
        (await PersonWord.ReadAsync(request(query, json))).By.ShouldBe(by);
    }
}
