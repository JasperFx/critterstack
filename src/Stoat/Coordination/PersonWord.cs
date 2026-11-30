using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Stoat.Coordination;

/// <summary>Who did a person's control, and why, as a JSON body says it.</summary>
public record PersonWordRequest(string? By = null, string? Reason = null);

/// <summary>
/// One convention for <c>by</c> on a person's controls (net11 gotcha 17): the go-ahead, the merge pill and the rest take it in a JSON
/// body, while re-verify, allow-asserted, CI off, a stand-in and a review's sign-off took it only as <c>?by=</c>, so a caller sending a
/// body was recorded as <c>stoat-ui</c>. Those now take either: the query string first (what the plan page sends), else the body.
/// </summary>
public static class PersonWord
{
    public const string Anonymous = "critterstack-ui";

    public static async Task<PersonWordRequest> ReadAsync(HttpRequest request)
    {
        var body = await bodyOf(request);
        return new PersonWordRequest(
            first(request.Query["by"].FirstOrDefault(), body?.By) ?? Anonymous,
            first(request.Query["reason"].FirstOrDefault(), body?.Reason));
    }

    private static string? first(string? query, string? body)
        => !string.IsNullOrWhiteSpace(query) ? query : !string.IsNullOrWhiteSpace(body) ? body.Trim() : null;

    private static async Task<PersonWordRequest?> bodyOf(HttpRequest request)
    {
        if (!request.HasJsonContentType() || request.ContentLength == 0) return null;
        try
        {
            return await request.ReadFromJsonAsync<PersonWordRequest>(request.HttpContext.RequestAborted);
        }
        catch (JsonException)
        {
            // A body that is not the shape says nothing about who: the query string or the default stands, as before.
            return null;
        }
    }
}
