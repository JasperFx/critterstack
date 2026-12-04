using JasperFx.Events.EventModeling;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// JasperFx 2.85.0 appended <c>SlicePattern.Query</c> (wire value 4, jasperfx#1003), and Wolverine
/// 6.50 derives every read-only GET chain as one. A slice node has to be able to say so, on every
/// wire a plan travels: YAML, the HTTP API, MCP results and the store. Each test is named for the
/// wrong answer it refuses.
/// </summary>
public class SlicePatternQueryTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("slice-query");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private const string QueryPlan =
        """
        schema: 1
        plan: reads
        nodes:
          - id: get-wallet
            kind: slice
            slice: GetWallet
            pattern: query
            domain: Wallets
            specs: [Wallet/Reading a wallet]
        """;

    [Fact]
    public void a_query_slice_parses_instead_of_being_refused_as_an_unknown_pattern()
    {
        var result = PlanParser.Parse(QueryPlan);

        result.Errors.ShouldBeEmpty();
        result.Document!.FindNode("get-wallet")!.Pattern.ShouldBe(SlicePatternKind.Query);
    }

    [Fact]
    public void the_refusal_for_an_unknown_pattern_names_query_among_the_allowed_ones()
    {
        var result = PlanParser.Parse(QueryPlan.Replace("pattern: query", "pattern: lookup"));

        result.Errors.ShouldContain(x => x.Contains("unknown pattern 'lookup'") && x.Contains("query"));
    }

    [Theory]
    [InlineData(SlicePatternKind.Command, "command")]
    [InlineData(SlicePatternKind.View, "view")]
    [InlineData(SlicePatternKind.Automation, "automation")]
    [InlineData(SlicePatternKind.Translation, "translation")]
    [InlineData(SlicePatternKind.Query, "query")]
    public void every_pattern_round_trips_through_the_one_wire_vocabulary(SlicePatternKind kind, string wire)
    {
        PlanWire.ToWire(kind).ShouldBe(wire);
        PlanWire.TryPattern(wire, out var back).ShouldBeTrue();
        back.ShouldBe(kind);
        PlanWire.PatternNames.Split(", ").ShouldContain(wire);
    }

    [Fact]
    public void the_kind_mirrors_jasperfx_slice_pattern_by_name_and_by_ordinal()
    {
        // The plan's kind and the descriptor's pattern are one vocabulary. A JasperFx member critterstack
        // does not name would be a slice node unable to say what the Event Model says.
        Enum.GetNames<SlicePatternKind>().ShouldBe(Enum.GetNames<SlicePattern>());
        foreach (var kind in Enum.GetValues<SlicePatternKind>())
        {
            ((int)kind).ShouldBe((int)Enum.Parse<SlicePattern>(kind.ToString()));
        }

        ((int)SlicePatternKind.Query).ShouldBe(4);
    }

    [Fact]
    public void a_pattern_this_build_does_not_name_writes_instead_of_throwing()
    {
        // An ordinal read back from a newer store must not fail a plan read, a view or an export.
        Should.NotThrow(() => PlanWire.ToWire((SlicePatternKind)99)).ShouldBe("99");
    }

    [Fact]
    public async Task a_query_slice_survives_the_store_and_exports_as_query()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("reads", QueryPlan, "file:reads.yaml"), ct))
            .Succeeded.ShouldBeTrue();

        var plan = (await _host.Plans.LoadAsync(ct)).Find("reads")!.Document!;
        plan.FindNode("get-wallet")!.Pattern.ShouldBe(SlicePatternKind.Query);

        var yaml = PlanParser.Export(plan);
        yaml.ShouldContain("pattern: query");

        var reimported = await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("reads", yaml, "round-trip"), ct);
        reimported.Errors.ShouldBeEmpty();
        reimported.EventsAppended.ShouldBe(0, $"the export was not faithful:\n{yaml}");
    }

    [Fact]
    public async Task a_query_slice_can_be_added_over_the_authoring_surface()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("reads", QueryPlan, "file:reads.yaml"), ct))
            .Succeeded.ShouldBeTrue();

        var added = await _host.Bus.InvokeAsync<PlanCommandResult>(new AddPlanNode("reads",
            new NodeSpec { Id = "list-wallets", Kind = "slice", Pattern = "query" }, "agent"), ct);

        added.Errors.ShouldBeEmpty();
        (await _host.Plans.LoadAsync(ct)).Find("reads")!.Document!.FindNode("list-wallets")!
            .Pattern.ShouldBe(SlicePatternKind.Query);
    }
}
