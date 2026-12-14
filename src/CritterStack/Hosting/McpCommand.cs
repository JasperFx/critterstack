using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CritterStack.Coordination.Gates;

namespace CritterStack.Hosting;

/// <summary>
/// <c>critterstack mcp list</c> and <c>critterstack mcp call &lt;tool&gt; ['&lt;json arguments&gt;']</c> (critterstack#32): the MCP tools
/// from a script or a session that has no critterstack MCP server registered, without speaking JSON-RPC by hand. Each is one
/// stateless <c>POST /api/mcp</c> to the running server (<c>--url</c>, else <c>CRITTERSTACK_URL</c>, else
/// <c>http://localhost:5525</c>). Answered in <c>Program.cs</c> before any host is built, like <c>gate exec</c>.
/// </summary>
/// <remarks>
/// <c>call</c> prints the tool's text answer as it is (most tools answer JSON) and exits 1 when the tool refused: an MCP error, or
/// an answer that is a JSON object with an <c>error</c>. <c>-</c> as the arguments reads them from standard input.
/// </remarks>
public static class McpCommand
{
    public const string Usage =
        "usage: critterstack mcp list [--json] [--url <critterstack url>]\n" +
        "       critterstack mcp call <tool> ['<json arguments>' | -] [--url <critterstack url>]";

    public record Options(string Verb, string? Tool, string? Arguments, bool Json, string Url);

    public static bool Matches(string[] args) => args is ["mcp", ..];

    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, List<string> errors)
    {
        string? verb = null, tool = null, arguments = null, url = null;
        var json = false;
        for (var i = 1; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--url" when i + 1 < args.Count: url = args[++i]; break;
                case "--json": json = true; break;
                case var flag when flag.StartsWith("--", StringComparison.Ordinal): errors.Add($"unknown or incomplete option '{flag}'"); break;
                case var word when verb is null: verb = word; break;
                case var word when verb == "call" && tool is null: tool = word; break;
                case var word when verb == "call" && arguments is null: arguments = word; break;
                case var extra: errors.Add($"unexpected argument '{extra}'"); break;
            }
        }

        if (verb is not ("list" or "call")) errors.Add(verb is null ? "say list or call" : $"'{verb}' is not list or call");
        if (verb == "call" && string.IsNullOrWhiteSpace(tool)) errors.Add("call needs the tool's name (critterstack mcp list names them)");

        return errors.Count > 0
            ? null
            : new Options(verb!, tool, arguments, json, url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination);
    }

    /// <summary>The entry point <c>Program.cs</c> calls.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.GetEnvironmentVariable, errors);
        if (options is null)
        {
            foreach (var error in errors) Console.Error.WriteLine($"critterstack mcp: {error}");
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (options.Arguments == "-") options = options with { Arguments = await Console.In.ReadToEndAsync() };

        // A tool may park (await_events, ask_person) for up to four minutes.
        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
        return await RunAsync(options, http, Console.Out, Console.Error);
    }

    /// <summary>0 when answered, 1 when the tool refused or the server did not answer, 2 for arguments that are not a JSON object.
    /// Separate from the entry point so a test can hand it an in-process client.</summary>
    public static async Task<int> RunAsync(Options options, HttpClient http, TextWriter output, TextWriter log, CancellationToken token = default)
    {
        JsonNode? arguments = null;
        if (options.Verb == "call" && !string.IsNullOrWhiteSpace(options.Arguments))
        {
            try
            {
                arguments = JsonNode.Parse(options.Arguments);
            }
            catch (JsonException e)
            {
                await log.WriteLineAsync($"critterstack mcp call: the arguments are not JSON ({e.Message})");
                return 2;
            }

            if (arguments is not JsonObject)
            {
                await log.WriteLineAsync("critterstack mcp call: the arguments must be a JSON object, like '{\"slug\": \"my-plan\"}'");
                return 2;
            }
        }

        var request = options.Verb == "list"
            ? new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list", ["params"] = new JsonObject() }
            : new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = options.Tool, ["arguments"] = arguments ?? new JsonObject() }
            };

        JsonNode answer;
        try
        {
            answer = await PostAsync(http, request, token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            await log.WriteLineAsync($"critterstack mcp: no answer from critterstack at {http.BaseAddress} ({e.Message})");
            return 1;
        }

        if (answer["error"] is { } failure)
        {
            await log.WriteLineAsync($"critterstack mcp: {failure["message"]?.GetValue<string>() ?? failure.ToJsonString()}");
            return 1;
        }

        var result = answer["result"];
        if (options.Verb == "list")
        {
            var tools = result?["tools"]?.AsArray() ?? [];
            if (options.Json)
            {
                await output.WriteLineAsync(tools.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }

            foreach (var tool in tools.OrderBy(x => x?["name"]?.GetValue<string>(), StringComparer.Ordinal))
            {
                await output.WriteLineAsync($"{tool?["name"]?.GetValue<string>(),-28} {FirstSentence(tool?["description"]?.GetValue<string>())}");
            }

            return 0;
        }

        var text = string.Join("\n", (result?["content"]?.AsArray() ?? [])
            .Where(x => x?["type"]?.GetValue<string>() == "text")
            .Select(x => x!["text"]!.GetValue<string>()));
        await output.WriteLineAsync(Readable(text));

        return result?["isError"]?.GetValue<bool>() == true || Refused(text) ? 1 : 0;
    }

    private static readonly JsonSerializerOptions ReadableJson = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>A JSON answer written again with its apostrophes and dashes as themselves (the server escapes them as <c>\u0027</c>),
    /// still JSON; any other text as it came.</summary>
    public static string Readable(string text)
    {
        try
        {
            return JsonNode.Parse(text) is { } json ? json.ToJsonString(ReadableJson) : text;
        }
        catch (JsonException)
        {
            return text;
        }
    }

    /// <summary>A critterstack tool refuses with a JSON object holding <c>error</c>.</summary>
    public static bool Refused(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject answer && answer.ContainsKey("error");
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>One stateless JSON-RPC post to <c>/api/mcp</c>, reading a plain JSON answer or a Server-Sent Events one.</summary>
    public static async Task<JsonNode> PostAsync(HttpClient http, JsonNode request, CancellationToken token)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/mcp")
        {
            Content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json")
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await http.SendAsync(message, token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"POST /api/mcp answered {(int)response.StatusCode}: {Coordination.Refusals.ReasonIn(body)}");

        return JsonNode.Parse(AnswerOf(body)) ?? throw new InvalidOperationException("POST /api/mcp answered nothing");
    }

    /// <summary>The JSON-RPC answer in a response body: the body itself, or the last <c>data:</c> line of an event stream.</summary>
    public static string AnswerOf(string body)
    {
        var data = body.Split('\n').Select(x => x.TrimEnd('\r')).Where(x => x.StartsWith("data:", StringComparison.Ordinal)).ToList();
        return data.Count > 0 ? data[^1]["data:".Length..].Trim() : body.Trim();
    }

    /// <summary>The first sentence of a tool's description, for the list.</summary>
    public static string FirstSentence(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return "";
        var text = description.ReplaceLineEndings(" ").Trim();
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end > 0 ? text[..(end + 1)] : text;
    }
}
