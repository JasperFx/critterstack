using Bobcat.Ui;
using CritterStack.Coordination.Observations;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// Who ran a run, on the composed run console (bobcat#906): Bobcat.Ui asks the host to name a run's agent session and
/// link to the host's page for it (<see cref="BobcatUiOptions.DescribeSession"/>). critterstack names it as its Agents
/// page does (the session's name, else the name its declaration gave, else the short id) and links to that session's
/// page, <c>/agents/{session}</c>. A session critterstack has never seen is left to Bobcat (null): the id, shortened.
/// </summary>
public static class RunSessionLinks
{
    /// <summary>The Agents page's entry for a session.</summary>
    public static string PathFor(string session) => $"/agents/{Uri.EscapeDataString(session)}";

    /// <summary>The label and link for a session, from what the store holds about it. Pure.</summary>
    public static RunSessionLink? Describe(string session, AgentSessionObservation? observed, AgentDeclaration? declared)
    {
        if (observed is null && declared is null) return null;
        var label = Present(observed?.Name) ?? Present(declared?.Agent) ?? ShortId(session);
        return new RunSessionLink(label, PathFor(session));
    }

    /// <summary>The hook itself: two document loads by key, once per session per page load.</summary>
    public static async ValueTask<RunSessionLink?> DescribeAsync(string session, IServiceProvider services, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(session)) return null;
        await using var query = services.GetRequiredService<IDocumentSessionFactory>().QuerySession();
        var observed = await query.LoadAsync<AgentSessionState>(AgentSessionState.KeyFor(session), ct);
        var declared = await query.LoadAsync<AgentDeclaration>(AgentDeclaration.KeyFor(session), ct);
        return Describe(session, observed?.Latest, declared);
    }

    /// <summary>A session id shortened as the Agents page shortens one: twelve characters and an ellipsis.</summary>
    public static string ShortId(string session) => session.Length > 12 ? $"{session[..12]}…" : session;

    private static string? Present(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
