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
    public static VoiceStatus Status(VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink) => voiceSwitch.Status(sink, queue.Count);

    [WolverinePost("/api/voice/on")]
    public static Task<IResult> On(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink)
        => turnAsync(context, voiceSwitch, queue, sink, true);

    [WolverinePost("/api/voice/off")]
    public static Task<IResult> Off(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink)
        => turnAsync(context, voiceSwitch, queue, sink, false);

    /// <summary>Mute for <c>?minutes=</c> (default 60), while it stays on.</summary>
    [WolverinePost("/api/voice/mute")]
    public static async Task<IResult> Mute(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return LocalPersonRequest.Refused(refusal);

        var minutes = context.Request.Query["minutes"].FirstOrDefault();
        TimeSpan duration;
        if (minutes is null) duration = DefaultMute;
        else if (int.TryParse(minutes, out var count) && count is > 0 and <= 24 * 60) duration = TimeSpan.FromMinutes(count);
        else return Results.BadRequest(new { errors = new[] { "'minutes' is a whole number of minutes, 1 to 1440" } });

        voiceSwitch.Mute(duration, (await PersonWord.ReadAsync(context.Request)).By!);
        return Results.Ok(voiceSwitch.Status(sink, queue.Count));
    }

    [WolverineDelete("/api/voice/mute")]
    public static async Task<IResult> Unmute(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return LocalPersonRequest.Refused(refusal);
        voiceSwitch.Mute(TimeSpan.Zero, (await PersonWord.ReadAsync(context.Request)).By!);
        return Results.Ok(voiceSwitch.Status(sink, queue.Count));
    }

    private static async Task<IResult> turnAsync(HttpContext context, VoiceSwitch voiceSwitch, VoiceQueue queue, ISpeechSink sink, bool on)
    {
        if (LocalPersonRequest.Refusal(context) is { } refusal) return LocalPersonRequest.Refused(refusal);
        voiceSwitch.Turn(on, (await PersonWord.ReadAsync(context.Request)).By!);
        return Results.Ok(voiceSwitch.Status(sink, queue.Count));
    }
}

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
