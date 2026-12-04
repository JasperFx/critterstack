using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CritterStack.Coordination;

/// <summary>
/// What an agent is told when it calls a tool with the wrong arguments. The SDK's own answer to a missing argument is
/// "An error occurred invoking 'plan_status'.", which names nothing; and critterstack's tools do not all spell a plan alike
/// (the plan tools take <c>slug</c> / <c>id</c>, the work loop <c>plan</c> / <c>node</c>), so an agent that guessed
/// <c>plan</c> for <c>plan_status</c> got that sentence and nothing to correct it with (found walking the docs as a new
/// user, 2026-10-27). A call missing a required argument is answered before the tool runs, naming what is missing, which
/// of the names it sent the tool does not take, and what it does take; the SDK's generic failure gets the same list.
/// </summary>
public static class McpArguments
{
    public const string Generic = "An error occurred invoking";

    /// <summary>Why this call cannot bind, or null when every required argument is there.</summary>
    public static string? Problem(Tool tool, IEnumerable<string>? given)
    {
        var (required, accepted) = shape(tool);
        var names = (given ?? []).ToList();
        var missing = required.Where(x => !names.Contains(x, StringComparer.Ordinal)).ToList();
        if (missing.Count == 0) return null;

        return $"{tool.Name} needs {quoted(missing)}" + strangers(names, accepted) + takes(tool.Name, required, accepted);
    }

    /// <summary>The SDK's generic failure, with the tool's arguments said after it, so the caller can see what it may have
    /// got wrong. Null for any other result.</summary>
    public static string? Explain(Tool tool, IEnumerable<string>? given, CallToolResult result)
    {
        if (result.IsError != true || result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text is not { } text
            || !text.StartsWith(Generic, StringComparison.Ordinal))
        {
            return null;
        }

        var (required, accepted) = shape(tool);
        return text.TrimEnd('.') + strangers((given ?? []).ToList(), accepted) + takes(tool.Name, required, accepted);
    }

    /// <summary>The answer, in the shape critterstack's tools refuse in: one JSON object with an <c>error</c>.</summary>
    public static CallToolResult Refusal(string message)
        => new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(new { error = message }) }]
        };

    /// <summary>The filter: check before the tool runs, and explain the SDK's generic failure after.</summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(McpRequestHandler<CallToolRequestParams, CallToolResult> next)
        => async (context, ct) =>
        {
            var tool = (context.MatchedPrimitive as McpServerTool)?.ProtocolTool;
            var given = context.Params?.Arguments?.Keys;
            if (tool is not null && Problem(tool, given) is { } problem) return Refusal(problem);

            var result = await next(context, ct);
            return tool is not null && Explain(tool, given, result) is { } explained ? Refusal(explained) : result;
        };

    private static (List<string> Required, List<string> Accepted) shape(Tool tool)
    {
        var schema = tool.InputSchema;
        var required = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList()
            : [];
        var accepted = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object
            ? p.EnumerateObject().Select(x => x.Name).ToList()
            : [];
        return (required, accepted);
    }

    private static string strangers(IReadOnlyList<string> given, IReadOnlyList<string> accepted)
    {
        var unknown = given.Where(x => !accepted.Contains(x, StringComparer.Ordinal)).ToList();
        return unknown.Count == 0 ? "" : $"; it takes no {quoted(unknown)}";
    }

    private static string takes(string name, IReadOnlyList<string> required, IReadOnlyList<string> accepted)
    {
        var optional = accepted.Where(x => !required.Contains(x, StringComparer.Ordinal)).ToList();
        return $". {name} takes {(required.Count == 0 ? "no required arguments" : quoted(required))}"
               + (optional.Count == 0 ? "" : $", and optionally {string.Join(", ", optional)}");
    }

    private static string quoted(IReadOnlyList<string> names) => string.Join(", ", names.Select(x => $"'{x}'"));
}
