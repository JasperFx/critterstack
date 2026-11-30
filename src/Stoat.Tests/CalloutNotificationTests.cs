using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Leads;
using Stoat.Coordination.Live;
using Stoat.Coordination.Observations;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Notifications;

namespace Stoat.Tests;

/// <summary>
/// stoat#116: opt-in notifications for the callouts that need a person. Off by default, once per callout, and never
/// from a runner that is not connected. Each refusal has a test named for it.
/// </summary>
public class CalloutNotificationTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly NotificationSettings Settings =
        new(true, null, "json", NotificationSettings.DefaultKinds, "http://localhost:5526");

    private static PlanRunnerView runner(bool connected = true, params PlanRunnerCallout[] callouts)
        => new("outbox-1", "outbox", "/code/wolverine", null, "box", 4242, "running", connected, Noon, Noon, [], callouts, null, []);

    private static PlanRunnerCallout callout(string kind, string? node, DateTimeOffset at, AgentResume? resume = null)
        => new(kind, node, $"{kind} on {node}", at, resume);

    [Fact]
    public void notifications_are_off_by_default_off_a_mac_and_nothing_leaves_the_box()
    {
        var settings = NotificationSettings.From(new ConfigurationBuilder().Build(), macOS: false);

        settings.Enabled.ShouldBeFalse();
        // stoat#222: everything that waits on a person, never the go-aheads a fifty-issue plan would flood.
        settings.Kinds.ShouldBe(["question", "give-up", "review", "person", "stalled", "limit", "main-red", "drift"], ignoreOrder: true);
    }

    [Fact]
    public void each_callout_notifies_once_never_on_every_poll()
    {
        var (first, notified) = CalloutNotifier.Due(new HashSet<string>(), [runner(true, callout("question", "pass-safety", Noon))], Settings);
        first.ShouldHaveSingleItem().Title.ShouldBe("Stoat: outbox/pass-safety — question");

        // The next poll restamps the same callout with its own time: still the same callout.
        var (second, _) = CalloutNotifier.Due(notified, [runner(true, callout("question", "pass-safety", Noon.AddSeconds(5)))], Settings);
        second.ShouldBeEmpty();
    }

    [Fact]
    public void a_callout_that_went_away_and_came_back_notifies_again()
    {
        var (_, notified) = CalloutNotifier.Due(new HashSet<string>(), [runner(true, callout("give-up", "core-mode", Noon))], Settings);
        var (_, cleared) = CalloutNotifier.Due(notified, [runner(true)], Settings);

        CalloutNotifier.Due(cleared, [runner(true, callout("give-up", "core-mode", Noon.AddHours(1)))], Settings).Send.ShouldHaveSingleItem();
    }

    [Fact]
    public void a_disconnected_runners_callouts_never_notify()
    {
        CalloutNotifier.Due(new HashSet<string>(), [runner(false, callout("question", "pass-safety", Noon))], Settings).Send.ShouldBeEmpty();
    }

    [Fact]
    public void only_the_configured_kinds_notify_and_the_sentence_carries_the_resume_and_the_link()
    {
        var resume = new AgentResume("s-1", "/code/wolverine-pass-safety", "cd /code/wolverine-pass-safety && claude --resume s-1");
        var send = CalloutNotifier.Due(new HashSet<string>(),
            [runner(true, callout("go-ahead", "design", Noon), callout("question", "pass-safety", Noon, resume))], Settings).Send;

        var only = send.ShouldHaveSingleItem();
        only.Sentence.ShouldBe("Stoat: outbox/pass-safety — question: question on pass-safety\n"
                               + "Resume it: cd /code/wolverine-pass-safety && claude --resume s-1\nhttp://localhost:5526/plans/outbox/nodes/pass-safety");
    }

    // ------------------------------------------------------------------- the webhook, end to end

    private sealed class Capture : HttpMessageHandler
    {
        public TaskCompletionSource<(string Url, string Body)> Posted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Posted.TrySetResult((request.RequestUri!.ToString(), await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public void a_question_waiting_on_a_person_notifies_once_and_one_with_the_lead_never_does()
    {
        // stoat#120: a worker's ask_person question needs no runner to reach the person's notifications.
        var asked = new ClaimQuestion("q1", "Ship it with the breaking rename?", [], "claude", null, Noon);
        RoutedQuestion[] questions =
        [
            new("outbox", "pass-safety", asked, QuestionRoutes.Person),
            new("outbox", "core-mode", asked with { Id = "q2", Needs = QuestionNeeds.Agent }, QuestionRoutes.Lead)
        ];

        var (first, notified) = CalloutNotifier.Due(new HashSet<string>(), [], Settings, questions);
        first.Single().ShouldSatisfyAllConditions(
            x => x.Node.ShouldBe("pass-safety"),
            x => x.Kind.ShouldBe("question"),
            x => x.Detail.ShouldBe("claude asks: Ship it with the breaking rename?"));

        CalloutNotifier.Due(notified, [], Settings, questions).Send.ShouldBeEmpty();

        // The lead dies: its question is the person's now, and it reaches them.
        var (fallback, _) = CalloutNotifier.Due(notified, [], Settings, [questions[0], questions[1] with { Route = QuestionRoutes.Person }]);
        fallback.Single().Node.ShouldBe("core-mode");
    }

    [Fact]
    public async Task a_configured_webhook_gets_the_callout_with_a_text_slack_reads()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(new PlanRunnerRegistration("outbox-1", "outbox", "/code/wolverine", null, "box", 4242, false));
        registry.Report("outbox-1", new PlanRunnerStatus("running", [], [callout("give-up", "core-mode", Noon)]));
        await using var stream = registry.Stream("outbox-1", null, TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken).GetAsyncEnumerator();
        (await stream.MoveNextAsync()).ShouldBeTrue();

        var capture = new Capture();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Stoat:Notifications:Webhook"] = "https://hooks.example/stoat" })
            .Build();
        using var service = new CalloutNotificationService(registry, new FixedPlanReader(PlanRegistry.Empty()),
            new FixedObservationReader(ObservationStores.Empty()), new CoordinationChangeSignal(), configuration, new Factory(capture),
            NullLogger<CalloutNotificationService>.Instance);

        await service.StartAsync(TestContext.Current.CancellationToken);
        var (url, body) = await capture.Posted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        url.ShouldBe("https://hooks.example/stoat");
        var json = System.Text.Json.JsonDocument.Parse(body).RootElement;
        json.GetProperty("text").GetString().ShouldStartWith("Stoat: outbox/core-mode — give-up: give-up on core-mode");
        json.GetProperty("kind").GetString().ShouldBe("give-up");
        json.GetProperty("link").GetString().ShouldBe("http://localhost:5526/plans/outbox/nodes/core-mode");
    }
}
