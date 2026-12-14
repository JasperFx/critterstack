namespace CritterStack.Coordination;

/// <summary>Who did a person's control, and why, as a JSON body says it.</summary>
public record PersonWordRequest(string? By = null, string? Reason = null);

/// <summary>
/// One convention for <c>by</c> on a person's controls (net11 gotcha 17): the merge pill and the rest take it in a JSON
/// body, while re-verify, allow-asserted, CI off, a stand-in and a review's sign-off took it only as <c>?by=</c>, so a caller sending a
/// body was recorded as the anonymous actor. Those take either: the query string first (what the plan page sends), else the body.
/// Wolverine binds both (critterstack#89): an endpoint takes <c>string? by, string? reason, PersonWordRequest? body</c>, the body
/// optional, and a body that is not JSON is Wolverine's 400 rather than a word silently dropped.
/// </summary>
public static class PersonWord
{
    public const string Anonymous = "critterstack-ui";

    /// <summary>The person's word from the bound query values and the optional body, the query first.</summary>
    public static PersonWordRequest Of(string? by, string? reason, PersonWordRequest? body)
        => new(first(by, body?.By) ?? Anonymous, first(reason, body?.Reason));

    /// <summary>Who, from <c>?by=</c> alone: the anonymous actor when it says nobody.</summary>
    public static string Of(string? by) => first(by, null) ?? Anonymous;

    private static string? first(string? query, string? body)
        => !string.IsNullOrWhiteSpace(query) ? query.Trim() : !string.IsNullOrWhiteSpace(body) ? body.Trim() : null;
}
