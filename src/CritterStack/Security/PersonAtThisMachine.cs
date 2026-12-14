using Microsoft.AspNetCore.Http;
using Wolverine.Http;

namespace CritterStack.Security;

/// <summary>
/// The Wolverine.HTTP middleware every person-only route carries (critterstack#91): <c>[Middleware(typeof(PersonAtThisMachine))]</c>.
/// Before anything binds from the request (the JSON body included), it asks <see cref="LocalPersonRequest.Refusal"/> and ends the
/// request with <see cref="LocalPersonRequest.Refused"/>'s 403 when the caller is not a person at this machine on critterstack's own page.
/// Over MCP only a plan's live lead relays these controls (<c>LeadRelay</c>); over REST this is what stops an agent with curl from
/// making a person's decision under a <c>by</c> it chose itself.
/// </summary>
public static class PersonAtThisMachine
{
    public static IResult Before(HttpContext context)
        => LocalPersonRequest.Refusal(context) is { } refusal ? LocalPersonRequest.Refused(refusal) : WolverineContinue.Result();
}
