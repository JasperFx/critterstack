namespace Stoat.Coordination.Sessions;

// Events earlier versions appended about the agent sessions on the machine: an agent's own declaration (stream
// declaration/{sessionId}) and a session's journal from Claude Code's hooks (stream journal/{sessionId}). Nothing appends them
// now, nothing reads them, and their snapshots fold to nothing: they stay, with their snapshot types registered, so a store
// that carries them still loads. Do not rename them: a stored event is found by its type's name.

public record AgentDeclared(
    string SessionId,
    string Agent,
    string Host,
    string? Cwd,
    string? Repository,
    string? Branch,
    string? Intent,
    string? Activity,
    DateTimeOffset At,
    DateTimeOffset ExpiresAt);

public record AgentActivityReported(string? Activity, DateTimeOffset At, DateTimeOffset ExpiresAt);

public record AgentDeparted(string? Reason, DateTimeOffset At);

public record SessionBegan(string SessionId, string? Source, string? Cwd, string? Model, DateTimeOffset At);

public record SessionEnded(string SessionId, string? Reason, DateTimeOffset At);

public record SessionCommitted(string SessionId, string Sha, string? Branch, string Subject, string? Cwd, DateTimeOffset At);

public record SessionOpenedPullRequest(string SessionId, string Url, DateTimeOffset At);

/// <summary>Earlier versions' snapshot of an agent's declaration. Folds to nothing.</summary>
public class AgentDeclaration
{
    public string Id { get; set; } = null!;

    public void Apply(AgentDeclared e)
    {
    }

    public void Apply(AgentActivityReported e)
    {
    }

    public void Apply(AgentDeparted e)
    {
    }
}

/// <summary>Earlier versions' snapshot of a session's journal. Folds to nothing.</summary>
public class SessionJournal
{
    public string Id { get; set; } = null!;

    public void Apply(SessionBegan e)
    {
    }

    public void Apply(SessionEnded e)
    {
    }

    public void Apply(SessionCommitted e)
    {
    }

    public void Apply(SessionOpenedPullRequest e)
    {
    }
}
