using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Reviews;

namespace Stoat.Tests;

/// <summary>
/// stoat#270 (design #248 case 2.3-2.5, decisions 6 and 7): a red gate's worker diagnoses it into findings, a person accepts each into
/// fix work or rejects it, and the gate waits on its fixes rather than being retried into the same red. Each refusal has a test named for it.
/// </summary>
public class GateFindingsTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: net11
        nodes:
          - id: marten-gate
            kind: test-run-gate
            title: Marten green on .NET 11
            repo: JasperFx/marten
          - id: release
            kind: test-run-gate
            depends_on: [marten-gate]
        """;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("gate-findings");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("net11", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private Task claim(string agent = "claude")
        => _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("net11", "marten-gate"), "net11", "marten-gate", agent, NodeClaim.DefaultLease), ct);

    private Task<ReviewCommandResult> submit(params ReviewFindingSpec[] findings)
        => _host.Bus.InvokeAsync<ReviewCommandResult>(new SubmitReview("net11", "marten-gate", "claude", "Re-ran each failing class alone.", findings), ct);

    private async Task<IReadOnlyList<NodeStatusView>> nodes()
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("net11")!, await _host.Reader.LoadAsync(ct)).Nodes;

    private async Task<NodeStatusView> node(string id) => (await nodes()).Single(x => x.Id == id);

    private Task<FindingAcceptance> accept(string findingId, NodeSpec? edits = null)
        => ReviewEndpoints.AcceptFindingAsync(_host.Bus, _host.Plans, _host.Reader, "net11", "marten-gate", findingId, edits, "jeremy", null, ct);

    private static readonly ReviewFindingSpec Precision = new(
        "Decimal precision changed under .NET 11", "Npgsql maps decimal to numeric(28,8) now: pin the column type in the mapping.",
        Cause: FindingCauses.Product, Repository: "JasperFx/marten",
        Evidence: new FindingEvidence(["Documents/Stores a decimal", "Documents/Queries by decimal"], "core", "net11.0", "fails alone too"));

    private static readonly ReviewFindingSpec Xcode = new(
        "No Xcode on the box", "The iOS sample needs Xcode 17 installed.", Cause: FindingCauses.Environment, FixKind: "person");

    [Fact]
    public async Task a_gate_finding_never_becomes_plan_work_without_a_person_accepting_it()
    {
        await claim();
        (await submit(Precision, Xcode)).Succeeded.ShouldBeTrue();

        // The plan is exactly what it was: a finding is a proposal.
        (await _host.Plans.LoadAsync(ct)).Find("net11")!.Document!.Nodes.Select(x => x.Id).ShouldBe(["marten-gate", "release"]);

        var gate = await node("marten-gate");
        (gate.Status, gate.Ready).ShouldBe(("findings", false));
        gate.Detail.ShouldBe("2 of 2 findings on its red wait for a person to accept or reject");
        gate.Needs.ShouldContain(NodeNeeds.Findings);
        gate.Review!.Findings.Select(x => (x.Id, x.Cause, x.Repository)).ShouldBe([
            ("f1", FindingCauses.Product, "JasperFx/marten"), ("f2", FindingCauses.Environment, null)]);
        gate.Review.Findings[0].Evidence!.FailingTests.ShouldBe(["Documents/Stores a decimal", "Documents/Queries by decimal"]);

        // And nobody but the gate's holder records them, and a gate is never signed off: its runs decide it.
        await _host.Bus.InvokeAsync<ClaimResult>(new ReleaseNode(NodeClaim.KeyFor("net11", "marten-gate"), "claude"), ct);
        (await submit(Precision)).Errors.Single().ShouldContain("claim_node first");
        (await _host.Bus.InvokeAsync<ReviewCommandResult>(new SignOffReview("net11", "marten-gate", "jeremy"), ct))
            .Errors.Single().ShouldContain("its runs decide it");
    }

    [Fact]
    public async Task a_gates_findings_say_their_cause_and_a_product_break_names_its_repository()
    {
        await claim();

        (await submit()).Errors.Single().ShouldContain("run it until it passes");
        (await submit(new ReviewFindingSpec("Red", "Something broke."))).Errors.Single().ShouldContain("needs a cause");
        (await submit(new ReviewFindingSpec("Red", "Something broke.", Cause: "gremlins"))).Errors.Single().ShouldContain("not one of product, test");
        (await submit(new ReviewFindingSpec("Red", "Something broke.", Cause: "product"))).Errors.Single().ShouldContain("name the repository");
        (await submit(new ReviewFindingSpec("Red", "Something broke.", Cause: "flaky", FixKind: "wish"))).Errors.Single().ShouldContain("fixKind 'wish'");

        // A review takes neither rule: its findings are about a design, not a red.
        ReviewHandler.FindingErrors([new ReviewFindingSpec("Loss", "Send inline.")], gate: false).ShouldBeEmpty();
    }

    [Fact]
    public async Task an_accepted_gate_finding_makes_the_gate_wait_on_its_fix()
    {
        await claim();
        await submit(Precision, Xcode);

        var accepted = await accept("f1");
        accepted.Errors.ShouldBeEmpty();
        accepted.Node.ShouldBe("marten-gate-f1");

        // An unbound issue in the repository the worker named, briefed with the finding and its evidence, upstream of the gate.
        var document = (await _host.Plans.LoadAsync(ct)).Find("net11")!.Document!;
        var fix = document.FindNode("marten-gate-f1")!;
        (fix.Kind, fix.Repo, fix.Issue).ShouldBe((PlanNodeKind.Issue, "JasperFx/marten", (int?)null));
        fix.Brief.ShouldContain("pin the column type");
        fix.Brief.ShouldContain("- `Documents/Stores a decimal`");
        fix.Brief.ShouldContain("Re-run alone: fails alone too");
        document.FindNode("marten-gate")!.DependsOn.ShouldContain("marten-gate-f1");

        // One finding is still open, so the gate still reads findings; rejected, the gate waits on its fix and says so.
        (await node("marten-gate")).Status.ShouldBe("findings");
        (await _host.Bus.InvokeAsync<ReviewCommandResult>(new RejectFinding("net11", "marten-gate", "f2", "Xcode is on the box now", "jeremy"), ct))
            .Succeeded.ShouldBeTrue();

        var gate = await node("marten-gate");
        gate.Status.ShouldNotBe("findings");
        gate.Ready.ShouldBeFalse();
        gate.Unmet.ShouldBe(["marten-gate-f1"]);
        gate.Detail.ShouldContain("waiting on its fixes: marten-gate-f1");
    }

    [Fact]
    public void a_gates_finding_proposes_an_unbound_issue_in_the_suggested_repository_and_a_person_may_make_it_a_person_node()
    {
        var gate = PlanParser.Parse(Document)!.Document!.FindNode("marten-gate")!;
        var finding = new ReviewFinding("f1", "Precision", "Pin the column.", null, null, Cause: FindingCauses.Product, Repository: "JasperFx/weasel",
            Evidence: new FindingEvidence(["Documents/Stores a decimal"], "core", "net11.0"));
        var record = new ReviewRecord { Submitted = true, Findings = [finding] };

        var proposed = ReviewEndpoints.ProposedFix(gate, record, finding, null);
        (proposed.Id, proposed.Kind, proposed.Repo, proposed.Issue, proposed.Steps).ShouldBe(("marten-gate-f1", "issue", "JasperFx/weasel", (int?)null, (List<GateStepSpec>?)null));
        proposed.DependsOn.ShouldBeEmpty();
        proposed.Brief.ShouldBe("Pin the column.\n\nFound on the test-run gate 'marten-gate' (cause: product).\nStep: core\nFramework: net11.0\nFailing tests:\n- `Documents/Stores a decimal`");

        // No suggested repository: the gate's own. A person's step names none.
        ReviewEndpoints.ProposedFix(gate, record, finding with { Repository = null }, null).Repo.ShouldBe("JasperFx/marten");
        var person = ReviewEndpoints.ProposedFix(gate, record, finding, new NodeSpec { Kind = "person", Title = "Install Xcode" });
        (person.Kind, person.Repo, person.Title).ShouldBe(("person", (string?)null, "Install Xcode"));
    }
}
