using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace CritterStack.Coordination;

// The cases the HTTP endpoints' unions share (critterstack#77, critterstack#90). An endpoint that only turned a result into
// 200 / 400 / 403 / 404 / 409 returns a C# union of its own 200 record and ONE `ProblemDetails` case, and Wolverine writes each
// case as its own response: the record as a 200 in JSON, the problem as `application/problem+json` with its own status.
//
// One error body for every refusal (critterstack#90): a ProblemDetails whose `errors` extension lists the reasons, so a client
// that read `{ "errors": [...] }` before still finds them where it looked. Wolverine's own refusals (a body that is not JSON,
// a query value that does not parse, a missing resource) are ProblemDetails too, and `Refusals.AddErrors`, registered through
// `AddProblemDetails` in Program.cs, gives them the same `errors` member. Readers take the one shape: `errors`, else `detail`.

/// <summary>Every refusal over the wire: a <see cref="ProblemDetails"/> carrying its reasons as the <c>errors</c> extension.</summary>
public static class Refusals
{
    /// <summary>The extension member that lists a refusal's reasons, one string each.</summary>
    public const string ErrorsKey = "errors";

    /// <summary>400: the request could not be acted on, and why.</summary>
    public static ProblemDetails BadRequest(string error) => Of(StatusCodes.Status400BadRequest, [error]);

    /// <inheritdoc cref="BadRequest(string)"/>
    public static ProblemDetails BadRequest(IEnumerable<string> errors) => Of(StatusCodes.Status400BadRequest, errors);

    /// <summary>404: what the request names is not here.</summary>
    public static ProblemDetails NotFound(string error) => Of(StatusCodes.Status404NotFound, [error]);

    /// <inheritdoc cref="NotFound(string)"/>
    public static ProblemDetails NotFound(IEnumerable<string> errors) => Of(StatusCodes.Status404NotFound, errors);

    /// <summary>409: the request conflicts with what is here (a claim someone else holds, a plan registered with errors).</summary>
    public static ProblemDetails Conflict(string error) => Of(StatusCodes.Status409Conflict, [error]);

    /// <inheritdoc cref="Conflict(string)"/>
    public static ProblemDetails Conflict(IEnumerable<string> errors) => Of(StatusCodes.Status409Conflict, errors);

    /// <summary>403: a route only a person at this machine may use, asked by something else (<see cref="Security.LocalPersonRequest"/>).</summary>
    public static ProblemDetails Forbidden(string error) => Of(StatusCodes.Status403Forbidden, [error]);

    /// <summary>
    /// A refusal with <paramref name="status"/>: its reasons as <c>errors</c>, joined as the <c>detail</c> for a reader that knows only
    /// ProblemDetails, and the status's reason phrase as the <c>title</c>.
    /// </summary>
    public static ProblemDetails Of(int status, IEnumerable<string> errors)
    {
        var reasons = errors.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        var problem = new ProblemDetails
        {
            Status = status,
            Title = ReasonPhrases.GetReasonPhrase(status),
            Detail = reasons.Length == 0 ? null : string.Join("; ", reasons)
        };
        problem.Extensions[ErrorsKey] = reasons;
        return problem;
    }

    /// <summary>The same refusal with one more member beside <c>errors</c> (a claim's holder, say), left out when null.</summary>
    public static ProblemDetails With(this ProblemDetails problem, string name, object? value)
    {
        if (value is not null) problem.Extensions[name] = value;
        return problem;
    }

    /// <summary>
    /// <c>AddProblemDetails</c>' hook: a problem written by anything else (Wolverine's 400 for a body or a query value it cannot read, its
    /// 404 for a missing resource, a 500) gets the <c>errors</c> member too, from its detail, else its title. A validation problem keeps
    /// its own <c>errors</c> (a map by field), which it writes under the same name.
    /// </summary>
    public static void AddErrors(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        if (problem is HttpValidationProblemDetails || problem.Extensions.ContainsKey(ErrorsKey)) return;

        var said = problem.Detail ?? problem.Title ?? (problem.Status is { } status ? ReasonPhrases.GetReasonPhrase(status) : null);
        problem.Extensions[ErrorsKey] = said is { Length: > 0 } ? new[] { said } : Array.Empty<string>();
    }

    /// <summary>
    /// What a refused response's body says, for the command line (<c>critterstack progress</c>, <c>voice</c>, <c>gate exec</c>, <c>mcp</c>, …):
    /// the ProblemDetails' <c>errors</c> joined, else its detail or title, else the body as it came (not JSON, or another shape).
    /// </summary>
    public static string ReasonIn(string body)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(body) is System.Text.Json.Nodes.JsonObject problem)
            {
                if (problem[ErrorsKey] is System.Text.Json.Nodes.JsonArray errors
                    && errors.Select(x => x is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var text) ? text : null)
                        .OfType<string>().Where(x => x.Length > 0).ToArray() is { Length: > 0 } reasons)
                    return string.Join("; ", reasons);
                if (problem["detail"]?.GetValueKind() == System.Text.Json.JsonValueKind.String) return problem["detail"]!.GetValue<string>();
                if (problem["title"]?.GetValueKind() == System.Text.Json.JsonValueKind.String) return problem["title"]!.GetValue<string>();
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }

        return body;
    }

    /// <summary>The reasons a refusal carries: its <c>errors</c>, else its detail. For tests and in-process callers reading a union's case.</summary>
    public static IReadOnlyList<string> ErrorsOf(ProblemDetails problem)
        => problem.Extensions.TryGetValue(ErrorsKey, out var errors) && errors is IEnumerable<string> list
            ? list.ToArray()
            : problem.Detail is { Length: > 0 } detail ? [detail] : [];
}

/// <summary>200: a command was taken, and whether it changed anything (false when it was already so).</summary>
public record ChangedView(bool Changed);

/// <summary>A command that changes something named in the route: 200 with whether it changed, or the refusal (400, 403, 404).</summary>
public union ChangeOutcome(ChangedView, ProblemDetails);

// A route only a person at this machine may use carries [Middleware(typeof(Security.PersonAtThisMachine))] (critterstack#91): its 403
// is written by the middleware before anything binds, as the same ProblemDetails (LocalPersonRequest.Refused), so no union carries a
// Forbidden case of its own.
