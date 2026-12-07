using JasperFx.Events.Documents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using CritterStack.Coordination.Progress;
using CritterStack.Coordination.Sessions;
using CritterStack.Coordination.Voice;
using Wolverine;

namespace CritterStack.Tests;

/// <summary>
/// The machine's one voice queue (critterstack#53): agents ask to be spoken with <c>speak: true</c>, and critterstack reads the reports
/// one at a time while a person has the voice on. ⚠️ Every sink here is a fake: no test ever makes the machine running it speak.
/// </summary>
public class VoiceTests
{
    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private sealed class FakeSink(bool available = true) : ISpeechSink
    {
        public List<string> Said { get; } = [];
        public bool Available => available;
        public string Describe => "fake {text}";

        public List<string?> Voices { get; } = [];

        public Task SpeakAsync(string text, string? voice, CancellationToken ct)
        {
            Said.Add(text);
            Voices.Add(voice);
            return Task.CompletedTask;
        }
    }

    private static readonly VoiceSettings Settings = new(false, "fake {text}", TimeSpan.FromMinutes(2), 60, TimeSpan.FromSeconds(20));

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));

    private VoiceQueue queue(VoiceSettings? settings = null) => new(settings ?? Settings, _clock);

    // ------------------------------------------------------------------- the queue's rules

    [Fact]
    public void a_message_that_waited_past_the_limit_is_dropped_rather_than_read_out_late()
    {
        var voice = queue();
        voice.Offer("gate", "the Kafka suite passed").ShouldBeNull();
        _clock.Advance(TimeSpan.FromMinutes(3));
        voice.Offer("docs", "the docs built").ShouldBeNull();

        voice.Next()!.Text.ShouldBe("the docs built");
        voice.Next().ShouldBeNull();
    }

    [Fact]
    public void a_message_repeated_while_it_waits_is_collapsed()
    {
        var voice = queue(Settings with { PerAgent = TimeSpan.Zero });
        voice.Offer("gate", "still running").ShouldBeNull();
        voice.Offer("gate", "still running").ShouldBe(VoiceRefusals.Repeated);
        voice.Count.ShouldBe(1);
    }

    [Fact]
    public void an_agent_is_heard_at_most_once_in_its_interval()
    {
        var voice = queue();
        voice.Offer("gate", "step one done").ShouldBeNull();
        voice.Offer("gate", "step two done").ShouldBe(VoiceRefusals.TooSoon);
        voice.Offer("docs", "another agent is not held back").ShouldBeNull();

        _clock.Advance(TimeSpan.FromSeconds(21));
        voice.Offer("gate", "step three done").ShouldBeNull();
    }

    [Fact]
    public void a_long_message_is_cut_at_a_word()
    {
        var voice = queue();
        voice.Offer("gate", string.Join(' ', Enumerable.Repeat("words", 40))).ShouldBeNull();

        var said = voice.Next()!.Text;
        said.Length.ShouldBeLessThanOrEqualTo(60);
        said.ShouldEndWith("words…");
        voice.Offer("other", "   ").ShouldBe(VoiceRefusals.Empty);
    }

    [Fact]
    public void an_agent_is_named_by_the_first_words_of_its_session()
    {
        VoiceQueue.ShortName("Fix the flaky Kafka test in wolverine").ShouldBe("Fix the flaky");
        VoiceQueue.ShortName(null).ShouldBe("an agent");
        new VoiceMessage("gate", "passed", DateTimeOffset.UtcNow).Spoken.ShouldBe("gate: passed");
    }

    // ------------------------------------------------------------------- the voice

    private (VoiceService Service, VoiceQueue Queue, VoiceSwitch Switch, FakeSink Sink) voice(bool available = true)
    {
        var q = queue(Settings with { PerAgent = TimeSpan.Zero });
        var s = new VoiceSwitch(Settings, _clock);
        var sink = new FakeSink(available);
        return (new VoiceService(q, s, sink, NullLogger<VoiceService>.Instance), q, s, sink);
    }

    [Fact]
    public async Task the_voice_is_off_until_a_person_turns_it_on_and_says_nothing_meanwhile()
    {
        var (service, q, s, sink) = voice();
        q.Offer("gate", "passed");

        (await service.SayNextAsync(ct)).ShouldBeFalse();
        sink.Said.ShouldBeEmpty();
        q.Count.ShouldBe(0);

        s.Turn(true, "jeremy");
        q.Offer("gate", "passed");
        q.Offer("docs", "built");
        (await service.SayNextAsync(ct)).ShouldBeTrue();
        (await service.SayNextAsync(ct)).ShouldBeTrue();
        sink.Said.ShouldBe(["gate: passed", "docs: built"]);
    }

    [Fact]
    public async Task muted_it_says_nothing_and_drops_what_waited_and_speaks_again_after()
    {
        var (service, q, s, sink) = voice();
        s.Turn(true, "jeremy");
        q.Offer("gate", "passed");

        s.Mute(TimeSpan.FromHours(1), "jeremy");
        q.Count.ShouldBe(0);
        q.Offer("gate", "during the mute");
        (await service.SayNextAsync(ct)).ShouldBeFalse();

        _clock.Advance(TimeSpan.FromMinutes(61));
        s.Speaks.ShouldBeTrue();
        q.Offer("docs", "after it");
        await service.SayNextAsync(ct);
        sink.Said.ShouldBe(["docs: after it"]);
    }

    [Fact]
    public async Task with_no_voice_on_the_machine_nothing_is_said_and_the_status_says_why()
    {
        var (service, q, s, sink) = voice(available: false);
        s.Turn(true, "jeremy");
        q.Offer("gate", "passed");

        (await service.SayNextAsync(ct)).ShouldBeFalse();
        var status = s.Status(new NoSpeechSink(), q.Count);
        status.On.ShouldBeTrue();
        status.Speaking.ShouldBeFalse();
        status.Voice.ShouldContain("CritterStack:Voice:Command");
    }

    // ------------------------------------------------------------------- the machine's voice, configured

    [Fact]
    public void the_voice_is_off_by_default_and_none_turns_the_command_off()
    {
        VoiceSettings.From(new ConfigurationBuilder().Build()).Enabled.ShouldBeFalse();

        var none = VoiceSettings.From(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["CritterStack:Voice:Command"] = "none" }).Build());
        none.Command.ShouldBeNull();
        SpeechSinks.For(none).Available.ShouldBeFalse();

        var linux = VoiceSettings.From(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["CritterStack:Voice:Command"] = "spd-say {text}", ["CritterStack:Voice:PerAgentSeconds"] = "5" }).Build());
        linux.Command.ShouldBe("spd-say {text}");
        linux.PerAgent.ShouldBe(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void a_message_is_one_argument_to_the_command_and_never_read_by_a_shell()
        => CommandSpeechSink.Arguments("say -v Samantha {text}", "gate: passed; rm -rf ~")
            .ShouldBe(["say", "-v", "Samantha", "gate: passed; rm -rf ~"]);

    // ------------------------------------------------------------------- a report that asks to be spoken

    [Fact]
    public void a_report_says_its_message_else_its_note_else_its_step_and_state()
    {
        var record = new ProgressRecord { Name = "gate", Steps = [new ProgressStep { Id = "kafka", Title = "Kafka suite" }] };
        ReportProgress report(string? message = null, string? note = null, string? step = null, string? state = null)
            => new("p", step, state, null, null, false, null, note, null, message, true, null, null, null);

        VoiceOffers.TextOf(report(message: "all green", note: "n"), record).ShouldBe("all green");
        VoiceOffers.TextOf(report(note: "37 of 120"), record).ShouldBe("37 of 120");
        VoiceOffers.TextOf(report(step: "kafka", state: "done"), record).ShouldBe("Kafka suite done");
        VoiceOffers.TextOf(report(), record).ShouldBeNull();
    }

    [Fact]
    public async Task a_spoken_report_is_queued_under_its_sessions_name_only_while_the_voice_speaks()
    {
        await using var host = await CritterStackHost.StartAsync("voice");
        await host.Recorder.RecordAsync(new AgentSessionObservation("s-1", "Kafka batch for Wolverine seven", "/code/wolverine", "/code/wolverine", "wolverine", true,
            "main", 100, "2.1.314", "cli", SessionStates.Running, null, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [],
            DateTimeOffset.UtcNow), ct);
        var started = await host.Bus.InvokeAsync<ProgressResult>(new StartProgress("run-1", "gate", "s-1", null, null, null, "worker", []), ct);
        var report = new ReportProgress("run-1", null, null, null, null, false, null, null, null, "the Kafka suite passed", true, null, null, null);

        var q = queue();
        var s = new VoiceSwitch(Settings, _clock);
        await VoiceOffers.OfferAsync(report, started.Record!, q, s, host.Services.GetRequiredService<IDocumentSessionFactory>(), ct);
        q.Count.ShouldBe(0);

        s.Turn(true, "jeremy");
        await VoiceOffers.OfferAsync(report, started.Record!, q, s, host.Services.GetRequiredService<IDocumentSessionFactory>(), ct);
        q.Next()!.Spoken.ShouldBe("Kafka batch for: the Kafka suite passed");

        // A report that does not ask is never spoken.
        await VoiceOffers.OfferAsync(report with { Speak = false, Message = "quiet" }, started.Record!, q, s,
            host.Services.GetRequiredService<IDocumentSessionFactory>(), ct);
        q.Count.ShouldBe(0);
    }

    [Fact]
    public void no_mcp_tool_switches_the_voice()
    {
        // An agent asks to be spoken (report_progress's speak); only a person turns the voice on or mutes it.
        RelayedControls.Tools().Select(x => x.Name).ShouldNotContain(x => x.Contains("voice") || x.Contains("mute") || x.Contains("speak"));
    }
}
