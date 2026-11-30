using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Leads;
using Stoat.Coordination.Live;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Notifications;

namespace Stoat.Tests;

/// <summary>
/// stoat#116: opt-in notifications for what waits on a person. Off by default off a Mac, and once per thing that waits.
/// </summary>
public class CalloutNotificationTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly NotificationSettings Settings =
        new(true, null, "json", NotificationSettings.DefaultKinds, "http://localhost:5526");

    private static RoutedQuestion asks(string node = "pass-safety", string id = "q1")
        => new("outbox", node, new ClaimQuestion(id, "Ship it with the breaking rename?", [], "claude", null, Noon), QuestionRoutes.Person);

    [Fact]
    public void notifications_are_off_by_default_off_a_mac_and_nothing_leaves_the_box()
    {
        var settings = NotificationSettings.From(new ConfigurationBuilder().Build(), macOS: false);

        settings.Enabled.ShouldBeFalse();
        // stoat#222: everything that waits on a person.
        settings.Kinds.ShouldBe(["question", "review", "person", "stalled"], ignoreOrder: true);
    }

    [Fact]
    public void a_question_that_went_away_and_came_back_notifies_again()
    {
        var (first, notified) = CalloutNotifier.Due(new HashSet<string>(), Settings, [asks()]);
        first.ShouldHaveSingleItem().Title.ShouldBe("Stoat: outbox/pass-safety — question");

        var (_, cleared) = CalloutNotifier.Due(notified, Settings, []);

        CalloutNotifier.Due(cleared, Settings, [asks()]).Send.ShouldHaveSingleItem();
    }

    [Fact]
    public void only_the_configured_kinds_notify_and_the_sentence_carries_the_link()
    {
        CalloutNotifier.Due(new HashSet<string>(), Settings with { Kinds = new HashSet<string> { "review" } }, [asks()]).Send.ShouldBeEmpty();

        var only = CalloutNotifier.Due(new HashSet<string>(), Settings, [asks()]).Send.ShouldHaveSingleItem();
        only.Sentence.ShouldBe("Stoat: outbox/pass-safety — question: claude asks: Ship it with the breaking rename?\n"
                               + "http://localhost:5526/plans/outbox/nodes/pass-safety");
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
        // stoat#120: an agent's ask_person question reaches the person's notifications.
        var asked = new ClaimQuestion("q1", "Ship it with the breaking rename?", [], "claude", null, Noon);
        RoutedQuestion[] questions =
        [
            new("outbox", "pass-safety", asked, QuestionRoutes.Person),
            new("outbox", "core-mode", asked with { Id = "q2", Needs = QuestionNeeds.Agent }, QuestionRoutes.Lead)
        ];

        var (first, notified) = CalloutNotifier.Due(new HashSet<string>(), Settings, questions);
        first.Single().ShouldSatisfyAllConditions(
            x => x.Node.ShouldBe("pass-safety"),
            x => x.Kind.ShouldBe("question"),
            x => x.Detail.ShouldBe("claude asks: Ship it with the breaking rename?"));

        CalloutNotifier.Due(notified, Settings, questions).Send.ShouldBeEmpty();

        // The lead dies: its question is the person's now, and it reaches them.
        var (fallback, _) = CalloutNotifier.Due(notified, Settings, [questions[0], questions[1] with { Route = QuestionRoutes.Person }]);
        fallback.Single().Node.ShouldBe("core-mode");
    }

    [Fact]
    public async Task a_configured_webhook_gets_the_notification_with_a_text_slack_reads()
    {
        var parsed = PlanParser.Parse("""
            schema: 1
            plan: outbox
            nodes:
              - id: sign-off
                kind: person
                title: Sign off the release
            """);
        parsed.Errors.ShouldBeEmpty();
        var plans = new PlanRegistry([new RegisteredPlan("outbox", PlanSource.Store, parsed.Document!, null, Noon, [])]);

        var capture = new Capture();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Stoat:Notifications:Webhook"] = "https://hooks.example/stoat",
                ["Stoat:Notifications:Desktop"] = "false",
                ["Stoat:Notifications:Kinds:0"] = "person"
            })
            .Build();
        using var service = new CalloutNotificationService(new FixedPlanReader(plans),
            new FixedObservationReader(ObservationStores.Empty()), new CoordinationChangeSignal(), configuration, new Factory(capture),
            NullLogger<CalloutNotificationService>.Instance);

        await service.StartAsync(TestContext.Current.CancellationToken);
        var (url, body) = await capture.Posted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        url.ShouldBe("https://hooks.example/stoat");
        var json = System.Text.Json.JsonDocument.Parse(body).RootElement;
        json.GetProperty("text").GetString().ShouldStartWith("Stoat: outbox/sign-off — person: Sign off the release is ready for you");
        json.GetProperty("kind").GetString().ShouldBe("person");
        json.GetProperty("link").GetString().ShouldBe("http://localhost:5526/plans/outbox/nodes/sign-off");
    }
}
