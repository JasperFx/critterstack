using System.Text.Json;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Leads;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#263 (#248 request 6b, decision 12): a person's reply on a <c>fix</c> callout is one more attempt in the budget that ran out, with their words
/// as the brief, recorded as theirs. Pure; the host half is <see cref="FixReplyTests"/>.
/// </summary>
public class FixReplyRuleTests
{
    private const string Repo = "JasperFx/weasel";
    private const string Own = "stoat/net11/weasel-tfm";

    private static PullRequestView pr(string head = "aaa1111", string? mergeable = "mergeable", string? mergeState = "clean", string? checks = "success",
        string? resolvedAt = null, bool resolvedUntested = false)
        => new(790, PullRequestView.UrlFor(Repo, 790), "open", checks, null, checks == "failure" ? ["test"] : [], null, mergeable, mergeState, head,
            null, "main", ResolvedAt: resolvedAt, ResolvedUntested: resolvedUntested);

    private static PullRequestView conflicting(string head = "aaa1111") => pr(head, "conflicting", "dirty");

    private static RunnerNode issue(PullRequestView open, CiOffView? ciOff = null, IReadOnlyList<LocalGateView>? gates = null)
        => new("weasel-tfm", "issue", "pr-open", false, null, Repo: Repo, Ref: $"{Repo}#788", OpenPrs: 1, OpenPrNumbers: [open.Number], Prs: [open],
            CiOff: ciOff, LocalGates: gates);

    private static FollowUpState state(int used = 0, bool canResume = true, FixGrant? granted = null, params string[] resumed)
        => new(true, canResume, false, used, resumed.ToHashSet(), Granted: granted);

    [Fact]
    public void a_person_reply_on_a_fix_callout_resumes_the_agent_with_one_more_attempt()
    {
        var red = issue(pr(checks: "failure"));

        // Both fixes spent: the runner calls a person.
        var stuck = FollowUps.Decide(red, state(used: 2), 2);
        stuck.Resume.ShouldBeNull();
        stuck.NeedsPerson.ShouldBe("CI red on #790 (test) after 2 fix attempts — needs a person");
        FollowUps.WhyNotGrant(red, state(used: 2), 2).ShouldBeNull("a reply can re-drive it");

        // The person replies: one more attempt in the budget that ran out, theirs, with their words as the brief.
        var resume = FollowUps.Decide(red, state(used: 2, granted: new FixGrant("jeremy", "The flaky test is #812's; skip nothing, rebase on main first.")), 2)
            .Resume.ShouldNotBeNull();
        resume.Kind.ShouldBe(FollowUpKind.FixCi);
        resume.Cause.ShouldBe(FixCauses.Own);
        resume.Attempt.ShouldBe(3);
        resume.MaxAttempts.ShouldBe(3);
        resume.Budget.ShouldBe("fix 3/3");
        resume.GrantedBy.ShouldBe("jeremy");

        var prompt = FollowUps.Prompt(resume, "/w/weasel-tfm", Own, []);
        prompt.ShouldContain("jeremy read why the runner stopped and gave you this one more attempt");
        prompt.ShouldContain("<brief>\nThe flaky test is #812's; skip nothing, rebase on main first.\n</brief>");
        prompt.ShouldContain("fix attempt 3 of 3");

        // A head the agent was already resumed on and pushed nothing new to: the reply re-drives that too, within the budget.
        var again = FollowUps.Decide(red, state(used: 1, granted: new FixGrant("jeremy", "try the other fixture"), resumed: $"{Repo}#790@aaa1111"), 2)
            .Resume.ShouldNotBeNull();
        again.Attempt.ShouldBe(2);
        again.MaxAttempts.ShouldBe(2);

        // Spent, the grant is gone: the next stop is a person's again.
        FollowUps.Decide(red, state(used: 3), 2).NeedsPerson.ShouldBe("CI red on #790 (test) after 3 fix attempts — needs a person");

        // A reply cannot re-drive an agent that is on it, or one this run cannot reach.
        FollowUps.WhyNotGrant(red, state(used: 2) with { Busy = true }, 2).ShouldBe("an agent is on 'weasel-tfm' right now");
        FollowUps.WhyNotGrant(red, state(used: 2, canResume: false), 2).ShouldNotBeNull().ShouldContain("cannot resume");

        // The runner takes the reply as the answer-question command it already knows.
        var command = new PlanRunnerCommand(Guid.NewGuid(), PlanRunnerCommands.AnswerQuestion, "weasel-tfm", "jeremy", DateTimeOffset.UtcNow, "rebase first");
        ResidentControl.Apply(new ResidentState(false), command, ["weasel-tfm"], _ => null).Answer.ShouldBe(new AnswerForAgent("weasel-tfm", "rebase first", "jeremy"));
    }

    [Fact]
    public void a_fix_callout_waits_in_the_chat_like_a_question_and_a_question_comes_first()
    {
        var node = new PlanNode { Id = "weasel-tfm", Kind = PlanNodeKind.Issue, Title = "Weasel TFM", DependsOn = [] };
        var at = DateTimeOffset.Parse("2026-11-12T18:00:00Z");
        var fix = new PlanRunnerCallout("fix", "weasel-tfm", "CI red on #790 (test) after 2 fix attempts — needs a person", at);
        var runner = new PlanRunnerView("weasel-1", "net11", "/code/weasel", Repo, "box", 1, "running", true, at, at, [], [fix], null, []);

        var waiting = NodeConversation.Build("net11", node, null, [], [], runner).Waiting.ShouldNotBeNull();
        waiting.Callout.ShouldBe("fix");
        waiting.Text.ShouldContain("after 2 fix attempts");
        waiting.RunnerId.ShouldBe("weasel-1");

        var asked = runner with { Callouts = [fix, new PlanRunnerCallout("question", "weasel-tfm", "Question for a person: v1 or v2?", at, Asked: true)] };
        NodeConversation.AnswerableCallout(asked, "weasel-tfm")!.Kind.ShouldBe("question");
        NodeConversation.AnswerableCallout(runner with { Callouts = [new PlanRunnerCallout("main-red", null, "main is red", at)] }, "weasel-tfm").ShouldBeNull();
    }
}

/// <summary>stoat#263 through the host: the reply's route to the runner, and why an agent can never buy itself an attempt.</summary>
public class FixReplyTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("fix-reply");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("net11", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: net11
        repos:
          weasel: JasperFx/weasel
        nodes:
          - id: weasel-tfm
            kind: issue
            repo: weasel
            issue: 788
        """;

    private static readonly string Key = NodeClaim.KeyFor("net11", "weasel-tfm");

    private static PlanRunnerRegistry runnerHoldingAFix()
    {
        var registry = new PlanRunnerRegistry(gone: _ => false);
        registry.Register(new PlanRunnerRegistration("weasel-1", "net11", "/code/weasel", "JasperFx/weasel", "box", 1, false));
        registry.Report("weasel-1", new PlanRunnerStatus("running", [],
            [new PlanRunnerCallout("fix", "weasel-tfm", "CI red on #790 (test) after 2 fix attempts — needs a person", DateTimeOffset.UtcNow)]));
        return registry;
    }

    private async Task<RunnerNode> served()
    {
        var status = PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("net11")!, await _host.Reader.LoadAsync(ct));
        var json = JsonSerializer.SerializeToElement(status, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return RunPlanCommand.RunnerNodesFor(json, new Dictionary<string, string> { ["weasel-tfm"] = "JasperFx/weasel" }).Single();
    }

    [Fact]
    public async Task a_persons_reply_on_a_fix_callout_goes_to_the_runner_as_answer_question_and_the_attempt_is_recorded_as_theirs()
    {
        var registry = runnerHoldingAFix();
        await using var listening = registry.Stream("weasel-1", null, TimeSpan.FromMinutes(1), ct).GetAsyncEnumerator(ct);
        var next = listening.MoveNextAsync();

        var sent = await ConversationEndpoints.Reply("net11", "weasel-tfm", new ConversationReplyRequest("The flake is #812's: rebase on main first.", "jeremy"),
            _host.Plans, _host.Reader, _host.Bus, registry, ct);
        sent.ShouldBeAssignableTo<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>()!.StatusCode.ShouldBe(202);

        (await next).ShouldBeTrue();
        listening.Current.Kind.ShouldBe(PlanRunnerCommands.AnswerQuestion);
        listening.Current.Node.ShouldBe("weasel-tfm");
        listening.Current.By.ShouldBe("jeremy");

        // The runner spends it as the person's: the claim stream keeps who granted it, and the card says fix 3/3.
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "net11", "weasel-tfm", "stoat-runner", TimeSpan.FromMinutes(30), "s1"), ct)).Succeeded.ShouldBeTrue();
        foreach (var (attempt, head, by) in new[] { (1, "aaa1111", "stoat-runner"), (2, "bbb2222", "stoat-runner"), (3, "bbb2222", "jeremy") })
            (await _host.Bus.InvokeAsync<FixAttemptResult>(new ReportFixAttempt(Key, FixCauses.Own, attempt, attempt == 3 ? 3 : 2, head, "JasperFx/weasel#790", by), ct))
                .Recorded.ShouldBeTrue();
        (await served()).FixBudget!.Fix.ShouldBe(new FixBudgetCount(3, 3, 790));
    }

    [Fact]
    public async Task an_agent_can_never_grant_itself_another_fix_attempt()
    {
        // No worker tool reaches a runner command, and the one tool that relays a reply is the plan's live lead's, naming a person.
        McpProfiles.WorkerTools.ShouldNotContain("answer_question");
        var registry = runnerHoldingAFix();
        var relayed = JsonDocument.Parse(await LeadTools.AnswerQuestion(_host.Bus, _host.Plans, _host.Reader, registry,
            "net11", "weasel-tfm", "give me one more go", "worker", "worker-session", relayFor: "jeremy", cancellationToken: ct)).RootElement;
        relayed.GetProperty("error").GetString().ShouldBe("refused");
        registry.All().Single().Commands.ShouldBeEmpty();

        // What an agent can write is the budget's record, and the runner never reads a budget's size from it: an inflated max buys nothing.
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "net11", "weasel-tfm", "stoat-runner", TimeSpan.FromMinutes(30), "s1"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<FixAttemptResult>(new ReportFixAttempt(Key, FixCauses.Own, 1, 2, "aaa1111", "JasperFx/weasel#790", "stoat-runner"), ct)).Recorded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<FixAttemptResult>(new ReportFixAttempt(Key, FixCauses.Own, 2, 9, "bbb2222", "JasperFx/weasel#790", "worker"), ct)).Recorded.ShouldBeTrue();

        var node = await served();
        var rebuilt = FollowUps.Rebuild(node, "stoat-runner", "JasperFx/weasel");
        var red = new PullRequestView(790, PullRequestView.UrlFor("JasperFx/weasel", 790), "open", "failure", null, ["test"], null, "mergeable",
            "unstable", "ccc3333", null, "main");
        var decision = FollowUps.Decide(node with { Status = "pr-open", Prs = [red], OpenPrs = 1 },
            new FollowUpState(rebuilt.LaunchedHere, true, false, rebuilt.Used, rebuilt.Spent, Rebases: rebuilt.Rebases), 2);
        decision.Resume.ShouldBeNull();
        decision.NeedsPerson.ShouldBe("CI red on #790 (test) after 2 fix attempts — needs a person");
    }
}
