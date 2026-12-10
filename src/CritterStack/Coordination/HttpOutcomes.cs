using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CritterStack.Coordination;

// The cases the HTTP endpoints' unions share (critterstack#77). An endpoint that only turned a result into 200 / 400 / 404 / 409
// returns a C# union of these and its own 200 record, and Wolverine writes each case with the status its type declares: an
// unmarked case is a 200 written as JSON (wolverine#6266). Each refusal is `{ "errors": [...] }`, the body every one of them
// had as an anonymous object, so the wire did not change.

/// <summary>400: the request could not be acted on, and why.</summary>
[ProducesResponseType(StatusCodes.Status400BadRequest)]
public record BadRequestErrors(IReadOnlyList<string> Errors)
{
    public BadRequestErrors(string error) : this([error]) { }
}

/// <summary>404: what the request names is not here.</summary>
[ProducesResponseType(StatusCodes.Status404NotFound)]
public record NotFoundErrors(IReadOnlyList<string> Errors)
{
    public NotFoundErrors(string error) : this([error]) { }
}

/// <summary>409: the request conflicts with what is here (a claim someone else holds, a plan registered with errors).</summary>
[ProducesResponseType(StatusCodes.Status409Conflict)]
public record ConflictErrors(IReadOnlyList<string> Errors)
{
    public ConflictErrors(string error) : this([error]) { }
}

/// <summary>403: a route only a person at this machine may use, asked by something else (<see cref="Security.LocalPersonRequest"/>).</summary>
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public record ForbiddenErrors(IReadOnlyList<string> Errors)
{
    public ForbiddenErrors(string error) : this([error]) { }
}

/// <summary>200: a command was taken, and whether it changed anything (false when it was already so).</summary>
public record ChangedView(bool Changed);

/// <summary>A command that changes something named in the route: 200 with whether it changed, 404 for nothing by that name, 400 refused.</summary>
public union ChangeOutcome(ChangedView, NotFoundErrors, BadRequestErrors);

/// <summary><see cref="ChangeOutcome"/> on a route only a person at this machine may use: 403 for anything else.</summary>
public union PersonChangeOutcome(ChangedView, NotFoundErrors, BadRequestErrors, ForbiddenErrors);
