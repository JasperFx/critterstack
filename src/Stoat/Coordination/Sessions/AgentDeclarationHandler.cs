using JasperFx.Events;
using Wolverine.Persistence.EventSourcing;

namespace Stoat.Coordination.Sessions;

// Commands. AgentDeclarationId is the stream key ("declaration/{sessionId}") — named so by
// convention, so [WriteModel] finds the identity on the command without being told.

public record DeclareAgent(
    string SessionId,
    string Agent,
    string Host,
    string? Cwd,
    string? Repository,
    string? Branch,
    string? Intent,
    string? Activity,
    TimeSpan Lease)
{
    public string AgentDeclarationId => AgentDeclaration.KeyFor(SessionId);
}

public record ReportAgentActivity(string SessionId, string Agent, string? Activity, TimeSpan Lease)
{
    public string AgentDeclarationId => AgentDeclaration.KeyFor(SessionId);
}

public record DepartAgent(string SessionId, string Agent, string? Reason)
{
    public string AgentDeclarationId => AgentDeclaration.KeyFor(SessionId);
}

/// <summary>
/// A declaration decision's answer. <see cref="Conflict"/> is set when a DIFFERENT agent holds a
/// live declaration for the session; <see cref="Errors"/> when the command could not be read at all.
/// <see cref="Appended"/> is false for an accepted command that was not news — an unchanged
/// heartbeat inside its lease's first half.
/// </summary>
public record DeclarationResult(
    AgentDeclaration? Declaration,
    AgentDeclaration? Conflict,
    IReadOnlyList<string> Errors,
    bool Appended)
{
    public bool Succeeded => Declaration is not null;

    public static DeclarationResult Refused(params string[] errors) => new(null, null, errors, false);
}

/// <summary>
/// The declaration decisions (stoat#53), store-agnostic exactly like <c>ClaimHandler</c>: they take
/// the stream so they can append explicitly and answer with a result for the tool that asked.
/// </summary>
/// <remarks>
/// A session id is an identity, and one agent may not wear another's: a live declaration by a
/// different agent refuses the command and names the holder, the way a live claim does. Once the
/// lease has gone, anyone may declare the id again — a restarted agent with a new name is the
/// ordinary case.
/// </remarks>
public static class AgentDeclarationHandler
{
    public static DeclarationResult Handle(
        DeclareAgent command,
        [WriteModel(Required = false)] IEventStream<AgentDeclaration> stream,
        DateTimeOffset now)
    {
        var errors = validate(command.SessionId, command.Agent);
        if (string.IsNullOrWhiteSpace(command.Host)) errors.Add("'host' (the machine the agent runs on) is required");
        if (command.Repository is { } repo && repo.Split('/') is not [{ Length: > 0 }, { Length: > 0 }])
            errors.Add($"repository '{repo}' must look like org/name");
        if (errors.Count > 0) return DeclarationResult.Refused([.. errors]);

        var lease = AgentDeclaration.ClampLease(command.Lease);
        var existing = stream.Aggregate;
        var live = existing is not null && existing.IsLiveAt(now);

        if (live && existing!.Agent != command.Agent) return new DeclarationResult(null, existing, [], false);

        // Re-declaring exactly what is already declared is a heartbeat, and a heartbeat inside the
        // lease's first half is not news.
        if (live && sameDeclaration(existing!, command) && !existing!.RenewalDueAt(now, lease))
        {
            return new DeclarationResult(existing, null, [], false);
        }

        var declared = new AgentDeclared(
            command.SessionId, command.Agent, command.Host, command.Cwd, command.Repository, command.Branch,
            command.Intent, command.Activity, now, now + lease);
        stream.AppendOne(declared);

        var view = existing ?? new AgentDeclaration();
        view.Apply(declared);
        return new DeclarationResult(view, null, [], true);
    }

    public static DeclarationResult Handle(
        ReportAgentActivity command,
        [WriteModel(Required = false)] IEventStream<AgentDeclaration> stream,
        DateTimeOffset now)
    {
        var errors = validate(command.SessionId, command.Agent);
        if (errors.Count > 0) return DeclarationResult.Refused([.. errors]);

        var existing = stream.Aggregate;
        if (existing is null || !existing.IsLiveAt(now))
        {
            return DeclarationResult.Refused(
                $"session '{command.SessionId}' has no live declaration — declare_agent first");
        }

        if (existing.Agent != command.Agent) return new DeclarationResult(null, existing, [], false);

        var lease = AgentDeclaration.ClampLease(command.Lease);
        var changed = command.Activity is not null && command.Activity != existing.Activity;
        if (!changed && !existing.RenewalDueAt(now, lease)) return new DeclarationResult(existing, null, [], false);

        var reported = new AgentActivityReported(command.Activity, now, now + lease);
        stream.AppendOne(reported);
        existing.Apply(reported);
        return new DeclarationResult(existing, null, [], true);
    }

    public static DeclarationResult Handle(
        DepartAgent command,
        [WriteModel(Required = false)] IEventStream<AgentDeclaration> stream,
        DateTimeOffset now)
    {
        var errors = validate(command.SessionId, command.Agent);
        if (errors.Count > 0) return DeclarationResult.Refused([.. errors]);

        var existing = stream.Aggregate;
        // Departing when nothing is live is already true — not an error, and nothing to record.
        if (existing is null || !existing.IsLiveAt(now)) return new DeclarationResult(existing ?? new AgentDeclaration(), null, [], false);
        if (existing.Agent != command.Agent) return new DeclarationResult(null, existing, [], false);

        var departed = new AgentDeparted(command.Reason, now);
        stream.AppendOne(departed);
        existing.Apply(departed);
        return new DeclarationResult(existing, null, [], true);
    }

    private static List<string> validate(string sessionId, string agent)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(sessionId)) errors.Add("'session' (the agent's session id) is required");
        else if (sessionId.Length > 128 || sessionId.Any(c => char.IsWhiteSpace(c) || c == '/'))
            errors.Add($"session id '{sessionId}' must be at most 128 characters, with no whitespace or '/'");
        if (string.IsNullOrWhiteSpace(agent)) errors.Add("'agent' (your agent identity) is required");
        return errors;
    }

    private static bool sameDeclaration(AgentDeclaration existing, DeclareAgent command)
        => existing.Host == command.Host
           && existing.Cwd == command.Cwd
           && existing.Repository == command.Repository
           && existing.Branch == command.Branch
           && existing.Intent == command.Intent
           && existing.Activity == command.Activity;
}
