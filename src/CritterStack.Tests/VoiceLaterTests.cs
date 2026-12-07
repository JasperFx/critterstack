using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Supervisor;
using CritterStack.Coordination.Voice;

namespace CritterStack.Tests;

/// <summary>
/// The voice, later (critterstack#54): the supervisor stream's events said with no agent asking, a question or a failure ahead of routine
/// reports; a voice per agent; quiet hours; and a page that speaks in the browser in place of the machine. ⚠️ Fakes only: nothing speaks.
/// </summary>
public class VoiceLaterTests
{
    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private sealed class FakeSink(bool available = true) : ISpeechSink
    {
        public List<(string Text, string? Voice)> Said { get; } = [];
        public bool Available => available;
        public string Describe => "fake";

        public Task SpeakAsync(string text, string? voice, CancellationToken ct)
        {
            Said.Add((text, voice));
            return Task.CompletedTask;
        }
    }

    private static readonly VoiceSettings Settings = new(true, "fake {text}", TimeSpan.FromMinutes(2), 200, TimeSpan.FromSeconds(20));

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));

    public VoiceLaterTests() => _clock.SetLocalTimeZone(TimeZoneInfo.Utc);

    private static SupervisorEvent e(string kind) => new() { Kind = kind, Repository = "JasperFx/wolverine", Pr = 6150 };

    // ------------------------------------------------------------------- spoken events

    [Fact]
    public void each_kind_of_event_is_said_as_a_person_would_say_it()
    {
        VoiceEvents.Of(e(SupervisorKinds.ChecksPassed)).ShouldBe(new SpokenEvent(VoiceEvents.Ci, "CI passed on wolverine 6150", false));
        VoiceEvents.Of(e(SupervisorKinds.ChecksFailed))!.Text.ShouldBe("CI failed on wolverine 6150");
        VoiceEvents.Of(new SupervisorEvent { Kind = SupervisorKinds.NeedAppeared, Need = NodeNeeds.Question, Nodes = [new SupervisorNode("p", "kafka-fix", "claimed")] })
            .ShouldBe(new SpokenEvent(VoiceEvents.Question, "a question for you on kafka fix", true));
        VoiceEvents.Of(new SupervisorEvent { Kind = SupervisorKinds.ProgressFinished, State = "failed", Name = "PushGate" })
            .ShouldBe(new SpokenEvent(VoiceEvents.Failure, "PushGate failed", true));
        VoiceEvents.Of(new SupervisorEvent { Kind = SupervisorKinds.PackagePublished, Package = "WolverineFx", Version = "7.0.0" })!.Text
            .ShouldBe("WolverineFx 7.0.0 published");
    }

    [Fact]
    public void routine_events_and_the_snapshot_are_never_said()
    {
        VoiceEvents.Of(e(SupervisorKinds.PrPushed)).ShouldBeNull();
        VoiceEvents.Of(new SupervisorEvent { Kind = SupervisorKinds.NeedAppeared, Need = NodeNeeds.Merge }).ShouldBeNull();
        VoiceEvents.Of(new SupervisorEvent { Kind = SupervisorKinds.ProgressFinished, State = "done" }).ShouldBeNull();
        VoiceEvents.Of(new SupervisorEvent { Type = SupervisorTypes.Snapshot, Kind = SupervisorKinds.ChecksPassed }).ShouldBeNull();
    }

    private (VoiceEventFeed Feed, VoiceQueue Queue, VoiceSwitch Switch) feed(params string[] kinds)
    {
        var queue = new VoiceQueue(Settings, _clock);
        var voice = new VoiceSwitch(Settings with { Events = kinds }, _clock);
        return (new VoiceEventFeed(null!, queue, voice, NullLogger<VoiceEventFeed>.Instance), queue, voice);
    }

    [Fact]
    public void only_the_kinds_a_person_turned_on_are_said_and_none_by_default()
    {
        VoiceSettings.From(new ConfigurationBuilder().Build()).Events.ShouldBeEmpty();

        var (silent, silentQueue, _) = feed();
        silent.Offer([e(SupervisorKinds.ChecksPassed)]).ShouldBe(0);
        silentQueue.Count.ShouldBe(0);

        var (spoken, queue, voice) = feed(VoiceEvents.Question);
        spoken.Offer([e(SupervisorKinds.ChecksPassed), new SupervisorEvent { Kind = SupervisorKinds.NeedAppeared, Need = NodeNeeds.Question }]).ShouldBe(1);

        voice.SayEvents([VoiceEvents.Ci, "nonsense"], "jeremy");
        voice.Events.ShouldBe([VoiceEvents.Ci]);
    }

    [Fact]
    public void a_question_or_a_failure_goes_ahead_of_routine_reports_and_is_never_held_back()
    {
        var (spoken, queue, _) = feed(VoiceEvents.Ci, VoiceEvents.Failure);
        queue.Offer("gate", "step one done").ShouldBeNull();
        queue.Offer("docs", "docs built").ShouldBeNull();
        spoken.Offer([e(SupervisorKinds.ChecksPassed), new SupervisorEvent { Kind = SupervisorKinds.ProgressFinished, State = "failed", Name = "PushGate" }]);
        // A failure right after: its speaker's interval never holds it back.
        spoken.Offer([new SupervisorEvent { Kind = SupervisorKinds.ProgressFinished, State = "failed", Name = "CommitGate" }]);

        Enumerable.Range(0, 5).Select(_ => queue.Next()!.Text)
            .ShouldBe(["PushGate failed", "CommitGate failed", "step one done", "docs built", "CI passed on wolverine 6150"]);
    }

    [Fact]
    public void the_events_wait_for_the_voice_to_be_on()
    {
        var (spoken, queue, voice) = feed(VoiceEvents.Ci);
        voice.Turn(false, "jeremy");
        spoken.Offer([e(SupervisorKinds.ChecksPassed)]).ShouldBe(0);
    }

    // ------------------------------------------------------------------- a voice per agent

    [Fact]
    public void each_agent_keeps_its_own_voice()
    {
        string[] voices = ["Samantha", "Daniel", "Karen"];
        var gate = VoiceQueue.VoiceFor("Kafka batch for", voices);
        VoiceQueue.VoiceFor("kafka batch for", voices).ShouldBe(gate);
        voices.ShouldContain(gate!);
        voices.Select((_, i) => VoiceQueue.VoiceFor($"agent {i}", voices)).Distinct().Count().ShouldBeGreaterThan(1);
        VoiceQueue.VoiceFor("anyone", []).ShouldBeNull();
    }

    [Fact]
    public async Task the_voice_is_passed_to_the_command_and_left_out_with_none()
    {
        CommandSpeechSink.Arguments("say -v {voice} {text}", "passed", "Daniel").ShouldBe(["say", "-v", "Daniel", "passed"]);
        CommandSpeechSink.Arguments("say -v {voice} {text}", "passed").ShouldBe(["say", "passed"]);

        var queue = new VoiceQueue(Settings with { Voices = ["Samantha", "Daniel"] }, _clock);
        var sink = new FakeSink();
        var service = new VoiceService(queue, new VoiceSwitch(Settings, _clock), sink, NullLogger<VoiceService>.Instance);
        queue.Offer("gate", "passed");
        await service.SayNextAsync(ct);
        sink.Said.Single().Voice.ShouldBe(VoiceQueue.VoiceFor("gate", ["Samantha", "Daniel"]));
    }

    [Fact]
    public void voices_events_and_quiet_hours_come_from_the_settings()
    {
        var settings = VoiceSettings.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CritterStack:Voice:Events"] = "question, failure, shouting",
            ["CritterStack:Voice:Voices"] = "Samantha,Daniel",
            ["CritterStack:Voice:QuietHours"] = "22:00-07:00"
        }).Build());

        settings.Events.ShouldBe([VoiceEvents.Question, VoiceEvents.Failure]);
        settings.Voices.ShouldBe(["Samantha", "Daniel"]);
        settings.QuietHours.ShouldBe((new TimeOnly(22, 0), new TimeOnly(7, 0)));
        VoiceSettings.ParseQuietHours("late").ShouldBeNull();
    }

    // ------------------------------------------------------------------- quiet hours

    [Fact]
    public void nothing_is_said_in_quiet_hours_and_what_waited_is_dropped()
    {
        var queue = new VoiceQueue(Settings with { QuietHours = (new TimeOnly(22, 0), new TimeOnly(7, 0)) }, _clock);
        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 7, 21, 59, 0, TimeSpan.Zero));
        queue.Offer("gate", "just before").ShouldBeNull();

        _clock.Advance(TimeSpan.FromMinutes(2));
        queue.Offer("gate", "after ten").ShouldBe(VoiceRefusals.Quiet);
        queue.Next().ShouldBeNull();
        queue.Count.ShouldBe(0);

        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 8, 7, 0, 0, TimeSpan.Zero));
        queue.Offer("gate", "morning").ShouldBeNull();
    }

    // ------------------------------------------------------------------- speaking in the browser

    [Fact]
    public async Task a_page_holding_the_voice_speaks_it_in_place_of_the_machine_even_with_no_voice_here()
    {
        var queue = new VoiceQueue(Settings, _clock);
        var sink = new FakeSink(available: false);
        var browser = new BrowserVoice(_clock);
        var voice = new VoiceSwitch(Settings, _clock);
        var service = new VoiceService(queue, voice, sink, NullLogger<VoiceService>.Instance, browser: browser);

        browser.Claim("tab-1");
        voice.Status(sink, 0, browser).Speaking.ShouldBeTrue();
        queue.Offer("gate", "passed");
        (await service.SayNextAsync(ct)).ShouldBeTrue();

        sink.Said.ShouldBeEmpty();
        var (messages, last) = browser.After(0);
        messages.Single().Text.ShouldBe("gate: passed");
        browser.After(last).Messages.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_closed_page_gives_the_voice_back_when_its_lease_runs_out()
    {
        var queue = new VoiceQueue(Settings, _clock);
        var sink = new FakeSink();
        var browser = new BrowserVoice(_clock);
        var service = new VoiceService(queue, new VoiceSwitch(Settings, _clock), sink, NullLogger<VoiceService>.Instance, browser: browser);

        browser.Claim("tab-1");
        _clock.Advance(BrowserVoice.Lease + TimeSpan.FromSeconds(1));
        browser.Holder.ShouldBeNull();

        queue.Offer("gate", "passed");
        await service.SayNextAsync(ct);
        sink.Said.Single().Text.ShouldBe("gate: passed");
    }

    [Fact]
    public void only_the_page_holding_the_voice_gives_it_back()
    {
        var browser = new BrowserVoice(_clock);
        browser.Claim("tab-2");
        browser.Release("tab-1");
        browser.Holder.ShouldBe("tab-2");
        browser.Release("tab-2");
        browser.Holder.ShouldBeNull();
    }
}
