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

namespace Stoat.Tests;

/// <summary>
/// stoat#263 (#248 request 6b, decision 12): a person's reply on a <c>fix</c> callout is one more attempt in the budget that ran out, with their words
/// as the brief, recorded as theirs. Pure; the host half is <see cref="FixReplyTests"/>.
/// </summary>
public class FixReplyRuleTests
{
    private const string Repo = "JasperFx/weasel";

    private static PullRequestView pr(string head = "aaa1111", string? mergeable = "mergeable", string? mergeState = "clean", string? checks = "success",
        string? resolvedAt = null, bool resolvedUntested = false)
        => new(790, PullRequestView.UrlFor(Repo, 790), "open", checks, null, checks == "failure" ? ["test"] : [], null, mergeable, mergeState, head,
            null, "main", ResolvedAt: resolvedAt, ResolvedUntested: resolvedUntested);

    private static PullRequestView conflicting(string head = "aaa1111") => pr(head, "conflicting", "dirty");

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
