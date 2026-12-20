using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination.Progress;
using CritterStack.Coordination.Voice;
using CritterStack.Security;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The machine's voice over HTTP (critterstack#53): off by default, switched only by a person at this machine, and a report that asks to
/// be spoken reaches the queue only while it is on. The spec host has no voice (CritterStack:Voice:Command none) and its voice service never
/// runs, so nothing here makes a sound.
/// </summary>
[BobcatFeature("Voice Http"), BobcatScenario]
public class VoiceHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private Task<VoiceStatus?> status() => Host.GetAsJson<VoiceStatus>("/api/voice");

    [Fact]
    public async Task The_voice_is_off_until_a_person_at_this_machine_turns_it_on()
    {
        try
        {
            // Given a fresh server, the voice is off
            (await status())!.On.ShouldBeFalse();

            // When a request without critterstack's person header asks to turn it on, as any web page could
            await Host.Scenario(x =>
            {
                x.Post.Url("/api/voice/on");
                NoBody(x);
                x.StatusCodeShouldBe(403);
            });
            (await status())!.On.ShouldBeFalse();

            // When a person at this machine turns it on
            await Host.Scenario(x =>
            {
                x.Post.Url("/api/voice/on?by=jeremy");
                NoBody(x);
                x.WithRequestHeader(LocalPersonRequest.Header, "page");
                x.StatusCodeShouldBe(200);
            });

            // Then it is on, saying it has no voice on this host
            var on = (await status())!;
            on.On.ShouldBeTrue();
            on.Available.ShouldBeFalse();
            on.By.ShouldBe("jeremy");

            // And a report asking to be spoken waits in the queue
            await Host.Scenario(x =>
            {
                x.Post.Json(new StartProgressRequest("gate", "voice-spec", By: "worker")).ToUrl("/api/progress");
                x.StatusCodeShouldBe(200);
            });
            await Host.Scenario(x => x.Post.Json(new { message = "the Kafka suite passed", speak = true }).ToUrl("/api/progress/voice-spec/report"));
            (await status())!.Waiting.ShouldBe(1);

            // And muting it for an hour drops what waited
            await Host.Scenario(x =>
            {
                x.Post.Url("/api/voice/mute?minutes=60");
                NoBody(x);
                x.WithRequestHeader(LocalPersonRequest.Header, "page");
                x.StatusCodeShouldBe(200);
            });
            var muted = (await status())!;
            muted.MutedUntil.ShouldNotBeNull();
            muted.Waiting.ShouldBe(0);
        }
        finally
        {
            await Host.Scenario(x =>
            {
                x.Delete.Url("/api/voice/mute");
                NoBody(x);
                x.WithRequestHeader(LocalPersonRequest.Header, "page");
            });
            await Host.Scenario(x =>
            {
                x.Post.Url("/api/voice/off");
                NoBody(x);
                x.WithRequestHeader(LocalPersonRequest.Header, "page");
            });
        }
    }

    [Fact]
    public async Task A_person_picks_the_events_said_aloud_and_a_page_can_take_the_voice()
    {
        try
        {
            // critterstack#54: no event is said until a person picks, and only a person picks
            (await status())!.Events.ShouldBeEmpty();
            await Host.Scenario(x =>
            {
                x.Put.Json(new VoiceEventsRequest(["question", "failure"])).ToUrl("/api/voice/events");
                x.StatusCodeShouldBe(403);
            });
            await Host.Scenario(x =>
            {
                x.Put.Json(new VoiceEventsRequest(["question", "failure"], "jeremy")).ToUrl("/api/voice/events");
                x.WithRequestHeader(LocalPersonRequest.Header, "page");
                x.StatusCodeShouldBe(200);
            });
            (await status())!.Events.ShouldBe(["question", "failure"]);

            // A page a person opted in takes the voice, which this host has none of
            await Host.Scenario(x =>
            {
                x.Post.Url("/api/voice/browser?tab=tab-1");
                NoBody(x);
                x.WithRequestHeader(LocalPersonRequest.Header, "page");
                x.StatusCodeShouldBe(200);
            });
            var held = (await status())!;
            held.InBrowser.ShouldBeTrue();
            held.Available.ShouldBeTrue();
            (await Host.GetAsJson<BrowserVoiceMessages>("/api/voice/browser/messages?after=0"))!.Holder.ShouldBe("tab-1");
        }
        finally
        {
            await Host.Scenario(x =>
            {
                x.Delete.Url("/api/voice/browser?tab=tab-1");
                NoBody(x);
                x.WithRequestHeader(LocalPersonRequest.Header, "page");
            });
            await Host.Scenario(x =>
            {
                x.Put.Json(new VoiceEventsRequest([])).ToUrl("/api/voice/events");
                x.WithRequestHeader(LocalPersonRequest.Header, "page");
            });
        }
    }
}
