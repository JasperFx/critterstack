using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Notifications;

namespace Stoat.Tests;

/// <summary>
/// stoat#222: Discord, terminal-notifier instead of Script Editor, and the events a person needs: a PR waiting for their review, a node
/// of theirs come ready, a stalled plan. Read from the statuses, so a notification never disagrees with the card.
/// </summary>
public class NotificationChannelTests
{
    private static readonly NotificationSettings Settings =
        new(true, null, "json", NotificationSettings.DefaultKinds, "http://localhost:5526");

    private const string Plan = """
        schema: 1
        plan: rel
        color: "#7c3aed"
        repos:
          wv: JasperFx/wolverine
        nodes:
          - id: fix
            kind: issue
            title: Map 409 conflicts
            repo: wv
            issue: 5353
          - id: ci-on
            kind: person
            title: Turn CI back on
          - id: later
            kind: person
            title: Publish
            depends_on: [fix]
        """;

    private static IReadOnlyDictionary<string, PlanStatusView> statuses(bool merged = false)
    {
        var document = PlanParser.Parse(Plan).Document!;
        var cache = new GitHubStatusCache();
        cache.Upsert(new GitHubObservation("JasperFx/wolverine#5353", "issue", "open", "t", [], [], [new ClosingPr(5370, merged ? "closed" : "open", merged)], false, DateTimeOffset.UtcNow));
        return PlanStatus.ForAll(new PlanRegistry([new RegisteredPlan("rel", PlanSource.Store, document, null, DateTimeOffset.UtcNow, [])]),
            ObservationStores.Empty() with { GitHub = cache });
    }

    [Fact]
    public void a_pr_waiting_for_review_and_a_node_of_yours_come_ready_each_notify_once_with_the_nodes_link()
    {
        var (send, notified) = CalloutNotifier.Due(new HashSet<string>(), [], Settings, statuses: statuses());

        var review = send.Single(x => x.Kind == "review");
        review.Detail.ShouldBe("PR #5370 waits for your review: Map 409 conflicts");
        review.Link.ShouldBe("http://localhost:5526/plans/rel/nodes/fix");
        review.Repository.ShouldBe("JasperFx/wolverine");
        review.Color.ShouldBe("#7c3aed");

        // Only the person node that is READY: one still waiting on its dependency says nothing yet.
        send.Where(x => x.Kind == "person").Select(x => x.Node).ShouldBe(["ci-on"]);

        CalloutNotifier.Due(notified, [], Settings, statuses: statuses()).Send.ShouldBeEmpty();
    }

    [Fact]
    public void a_merged_pr_is_no_review_to_notify()
    {
        CalloutNotifier.Due(new HashSet<string>(), [], Settings, statuses: statuses(merged: true)).Send.ShouldNotContain(x => x.Kind == "review");
    }

    [Fact]
    public void only_the_configured_kinds_are_read_from_the_statuses()
    {
        var questionsOnly = Settings with { Kinds = new HashSet<string> { "question" } };
        CalloutNotifier.Due(new HashSet<string>(), [], questionsOnly, statuses: statuses()).Send.ShouldBeEmpty();
    }

    [Fact]
    public void a_flood_is_the_most_urgent_few_and_one_summary_never_forty_notifications()
    {
        var due = Enumerable.Range(1, 8).Select(x => new CalloutNotification("rel", $"n{x}", "review", "waits", "l", null, $"k{x}"))
            .Append(new CalloutNotification("rel", "asks", "question", "an agent asks", "l", null, "q"))
            .ToList();

        var sent = CalloutNotifier.Batch(due, Settings);

        sent.Count.ShouldBe(NotificationSettings.MaxAtOnce);
        sent[0].Kind.ShouldBe("question");
        sent[^1].Kind.ShouldBe("summary");
        sent[^1].Detail.ShouldBe("5 more wait on you: 5 review");
        CalloutNotifier.Batch(due.Take(3).ToList(), Settings).Count.ShouldBe(3);
    }

    [Fact]
    public void discord_gets_an_embed_with_the_plan_node_and_link_and_nothing_in_an_agents_words_pings_anyone()
    {
        var notification = new CalloutNotification("rel", "fix", "question", "@everyone should I merge?", "http://localhost:5526/plans/rel/nodes/fix",
            "cd /w && claude --resume s1", "k", "Map 409 conflicts", "JasperFx/wolverine", "#7c3aed");

        var json = JsonSerializer.SerializeToElement(DiscordNotification.Payload(notification));

        json.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength().ShouldBe(0);
        var embed = json.GetProperty("embeds")[0];
        embed.GetProperty("title").GetString().ShouldBe("question: Map 409 conflicts");
        embed.GetProperty("url").GetString().ShouldBe("http://localhost:5526/plans/rel/nodes/fix");
        embed.GetProperty("color").GetInt32().ShouldBe(0x7c3aed);
        embed.GetProperty("fields").EnumerateArray().Select(x => x.GetProperty("value").GetString()).ShouldBe(["rel", "fix", "JasperFx/wolverine"]);
        embed.GetProperty("footer").GetProperty("text").GetString().ShouldBe("Resume it: cd /w && claude --resume s1");
    }

    [Fact]
    public void discords_retry_after_is_honoured_and_capped()
    {
        DiscordNotification.RetryAfter("""{"retry_after": 2.5}""").ShouldBe(TimeSpan.FromSeconds(2.5));
        DiscordNotification.RetryAfter("""{"retry_after": 600}""").ShouldBe(TimeSpan.FromSeconds(30));
        DiscordNotification.RetryAfter("not json").ShouldBe(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void discord_is_configured_by_its_webhook_alone()
    {
        var settings = NotificationSettings.From(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Stoat:Notifications:Discord:Webhook"] = "https://discord.com/api/webhooks/1/x" })
            .Build(), macOS: false);

        settings.Discord.ShouldBe("https://discord.com/api/webhooks/1/x");
        settings.Enabled.ShouldBeTrue();
    }

    [Fact]
    public void terminal_notifier_is_found_on_path_or_in_homebrew_and_a_click_opens_the_node()
    {
        TerminalNotifier.Find("/usr/bin:/bin", x => x == "/opt/homebrew/bin/terminal-notifier").ShouldBe("/opt/homebrew/bin/terminal-notifier");
        TerminalNotifier.Find("/usr/bin:/bin", _ => false).ShouldBeNull();

        var arguments = TerminalNotifier.Arguments(new CalloutNotification("rel", "fix", "review", "d", "http://localhost:5526/plans/rel/nodes/fix", null, "rel/fix/review/5370"), "PR waits");
        arguments.ShouldBe(["-title", "Stoat", "-subtitle", "review · rel/fix", "-message", "PR waits",
            "-open", "http://localhost:5526/plans/rel/nodes/fix", "-group", "rel/fix/review/5370"]);
    }

    [Fact]
    public void a_kinds_list_from_before_still_selects_a_callout_by_its_own_name()
    {
        var registry = new PlanRunnerView("rel-1", "rel", "/code/wolverine", null, "box", 4242, "running", true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [],
            [new PlanRunnerCallout("fix", "fix", "CI red on #5370", DateTimeOffset.UtcNow, null), new PlanRunnerCallout("review", "fix", "PR waits", DateTimeOffset.UtcNow, null)],
            null, []);
        var fixOnly = Settings with { Kinds = new HashSet<string> { "fix" } };

        var sent = CalloutNotifier.Due(new HashSet<string>(), [registry], fixOnly).Send.ShouldHaveSingleItem();

        sent.Kind.ShouldBe("review");
        sent.Detail.ShouldBe("CI red on #5370");
    }
}
