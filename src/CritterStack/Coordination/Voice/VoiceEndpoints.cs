using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Progress;
using CritterStack.Coordination.Sessions;
using CritterStack.Security;
using Wolverine.Http;

namespace CritterStack.Coordination.Voice;

/// <summary>
/// The voice's routes (critterstack#53). Reading is open; switching it is a person's at this machine, the first routes behind
/// <see cref="LocalPersonRequest"/>: the page's toggle sends its header, and so does <c>critterstack voice</c>. No MCP tool switches it.
/// </summary>
public static class VoiceEndpoints
{
    /// <summary>How long "mute" mutes when it says nothing else: an hour.</summary>
    public static readonly TimeSpan DefaultMute = TimeSpan.FromHours(1);

    [WolverineGet("/api/voice")]
    public static VoiceStatus Status(VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser) => voiceSwitch.Status(sink, queue.Count, browser, queue.Settings);

    [WolverinePost("/api/voice/on")]
    public static Task<VoiceOutcome> On(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser)
        => turnAsync(context, voiceSwitch, queue, sink, browser, true);

    [WolverinePost("/api/voice/off")]
    public static Task<VoiceOutcome> Off(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser)
        => turnAsync(context, voiceSwitch, queue, sink, browser, false);

    /// <summary>Mute for <c>?minutes=</c> (default 60), while it stays on.</summary>
    [WolverinePost("/api/voice/mute")]
    public static async Task<VoiceOutcome> Mute(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return new ForbiddenErrors(refusal);

        var minutes = context.Request.Query["minutes"].FirstOrDefault();
        TimeSpan duration;
        if (minutes is null) duration = DefaultMute;
        else if (int.TryParse(minutes, out var count) && count is > 0 and <= 24 * 60) duration = TimeSpan.FromMinutes(count);
        else return new BadRequestErrors("'minutes' is a whole number of minutes, 1 to 1440");

        voiceSwitch.Mute(duration, (await PersonWord.ReadAsync(context.Request)).By!);
        return voiceSwitch.Status(sink, queue.Count, browser, queue.Settings);
    }

    [WolverineDelete("/api/voice/mute")]
    public static async Task<VoiceOutcome> Unmute(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return new ForbiddenErrors(refusal);
        voiceSwitch.Mute(TimeSpan.Zero, (await PersonWord.ReadAsync(context.Request)).By!);
        return voiceSwitch.Status(sink, queue.Count, browser, queue.Settings);
    }

    /// <summary>A person picks which supervisor events are said aloud (critterstack#54): <c>{ "events": ["question", "failure"] }</c>.</summary>
    [WolverinePut("/api/voice/events")]
    public static async Task<VoiceOutcome> Events(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return new ForbiddenErrors(refusal);

        VoiceEventsRequest? body;
        try
        {
            body = await context.Request.ReadFromJsonAsync<VoiceEventsRequest>(context.RequestAborted);
        }
        catch (System.Text.Json.JsonException)
        {
            body = null;
        }

        if (body?.Events is not { } kinds) return new BadRequestErrors("send { \"events\": [...] }, each one of " + string.Join(", ", VoiceEvents.Kinds));
        if (kinds.FirstOrDefault(x => !VoiceEvents.Kinds.Contains(x)) is { } unknown)
            return new BadRequestErrors($"'{unknown}' is not one of {string.Join(", ", VoiceEvents.Kinds)}");

        voiceSwitch.SayEvents(kinds, body.By ?? PersonWord.Anonymous);
        return voiceSwitch.Status(sink, queue.Count, browser, queue.Settings);
    }

    /// <summary>A page a person opted in claims the voice, or renews its claim, and speaks in the browser (critterstack#54).</summary>
    [WolverinePost("/api/voice/browser")]
    public static VoiceOutcome ClaimBrowser(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return new ForbiddenErrors(refusal);
        if (context.Request.Query["tab"].FirstOrDefault() is not { Length: > 0 and <= 100 } tab)
            return new BadRequestErrors("name the page: ?tab=");

        browser.Claim(tab);
        return voiceSwitch.Status(sink, queue.Count, browser, queue.Settings);
    }

    [WolverineDelete("/api/voice/browser")]
    public static VoiceOutcome ReleaseBrowser(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return new ForbiddenErrors(refusal);
        browser.Release(context.Request.Query["tab"].FirstOrDefault());
        return voiceSwitch.Status(sink, queue.Count, browser, queue.Settings);
    }

    /// <summary>What the page holding the voice reads out: the messages after <c>?after=</c>.</summary>
    [WolverineGet("/api/voice/browser/messages")]
    public static BrowserVoiceMessages Messages(HttpContext context, BrowserVoice browser)
    {
        long.TryParse(context.Request.Query["after"].FirstOrDefault(), out var after);
        var (messages, last) = browser.After(after);
        return new BrowserVoiceMessages(messages, last, browser.Holder);
    }

    private static async Task<VoiceOutcome> turnAsync(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, BrowserVoice browser, bool on)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return new ForbiddenErrors(refusal);
        voiceSwitch.Turn(on, (await PersonWord.ReadAsync(context.Request)).By!);
        return voiceSwitch.Status(sink, queue.Count, browser, queue.Settings);
    }
}

/// <summary>A switch's answer: the voice as it now stands, 400 for a request it cannot read, 403 for anything but a person at this machine.</summary>
public union VoiceOutcome(VoiceStatus, BadRequestErrors, ForbiddenErrors);

/// <summary>Which supervisor events the voice says (critterstack#54).</summary>
public record VoiceEventsRequest(IReadOnlyList<string>? Events, string? By = null);

/// <summary>The page's messages to read out, the number to ask after next, and the page holding the voice.</summary>
public record BrowserVoiceMessages(IReadOnlyList<BrowserVoiceMessage> Messages, long Last, string? Holder);

/// <summary>
/// A progress report with <c>speak: true</c> offered to the voice queue (critterstack#53): what it says (its message, else its note, else
/// its step and state), prefixed with the agent's short name, its session's title shortened. Only while the voice speaks; otherwise the
/// report is recorded and nothing is queued.
/// </summary>
public static class VoiceOffers
{
    /// <summary>What a report says aloud, or null when it says nothing.</summary>
    public static string? TextOf(ReportProgress report, ProgressRecord record)
    {
        if (!string.IsNullOrWhiteSpace(report.Message)) return report.Message;
        if (!string.IsNullOrWhiteSpace(report.Note)) return report.Note;
        if (report.Step is { } step && report.State is { } state)
        {
            var title = record.Steps.FirstOrDefault(x => x.Id == step)?.Title ?? step;
            return $"{title} {state}";
        }

        return null;
    }

    /// <summary>Offer the report, when it asks to be spoken and the voice speaks. Why it was not queued, or null.</summary>
    public static async Task<string?> OfferAsync(ReportProgress report, ProgressRecord record, VoiceQueue? queue, VoiceSwitch? voiceSwitch,
        IDocumentSessionFactory store, CancellationToken ct)
    {
        if (!report.Speak || queue is null || voiceSwitch is null || !voiceSwitch.Speaks) return null;
        if (TextOf(report, record) is not { } text) return VoiceRefusals.Empty;

        string? name = null;
        if (record.Session is { Length: > 0 } session)
        {
            await using var query = store.QuerySession();
            var observed = await query.LoadAsync<AgentSessionState>(AgentSessionState.KeyFor(session), ct);
            var declared = await query.LoadAsync<AgentDeclaration>(AgentDeclaration.KeyFor(session), ct);
            name = observed?.Latest?.Name is { Length: > 0 } title ? title : declared?.Agent;
        }

        return queue.Offer(VoiceQueue.ShortName(name ?? record.By ?? record.Name), text);
    }
}
