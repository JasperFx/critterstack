using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Progress;

namespace CritterStack.Hosting;

/// <summary>
/// <c>critterstack progress start|add|report|finish</c> (critterstack#51): a shell or build script reports its steps through the
/// progress routes, one HTTP call per command. Answered in <c>Program.cs</c> before any host is built, like <c>gate exec</c>.
/// ⚠️ It never fails the script: with no server answering, or a refusal, it says so on stderr and exits 0. <c>start</c> prints the
/// progress id (one of its own when the server did not answer, so the script's later calls still have one); the other verbs read it
/// from <c>--id</c>, else <c>CRITTERSTACK_PROGRESS</c>.
/// </summary>
public static class ProgressCommand
{
    /// <summary>The variable a script exports the progress id in: <c>export CRITTERSTACK_PROGRESS=$(critterstack progress start …)</c>.</summary>
    public const string IdVariable = "CRITTERSTACK_PROGRESS";

    public const string Usage = """
        usage: critterstack progress start <name> [--id <id>] [--plan <slug> --node <id>] [--repository <owner/name>] [--by <who>]
                                                [--step <id>[:<title>]]... [--run-tag <tag>] [--url <critterstack url>]
               critterstack progress add    [--id <id>] [--parent <step>] --step <id>[:<title>]... [--run-tag <tag>]
               critterstack progress report [--id <id>] [--step <id>] [--state queued|running|done|failed|skipped]
                                                [--done <n>] [--total <n>|unknown] [--unit <word>] [--note <text>] [--exit-code <n>]
                                                [--message <text>] [--speak] [--title <text>] [--parent <step>] [--run-tag <tag>]
               critterstack progress finish [--id <id>] [--state done|failed|cancelled] [--message <text>] [--exit-code <n>]
        """;

    public record Options(string Verb, string? Id, string Url, JsonObject Body);

    public static bool Matches(string[] args) => args.Length >= 1 && args[0] == "progress";

    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, List<string> errors)
    {
        if (args.Count < 2 || args[1] is not ("start" or "add" or "report" or "finish"))
        {
            errors.Add("name a verb: start, add, report or finish");
            return null;
        }

        var verb = args[1];
        var body = new JsonObject();
        var steps = new JsonArray();
        string? id = null, url = null, name = null, runTag = null;

        for (var i = 2; i < args.Count; i++)
        {
            string next()
            {
                if (i + 1 < args.Count) return args[++i];
                errors.Add($"'{args[i]}' needs a value");
                return "";
            }

            switch (args[i])
            {
                case "--id": id = next(); break;
                case "--url": url = next(); break;
                case "--plan" when verb == "start": body["plan"] = next(); break;
                case "--node" when verb == "start": body["node"] = next(); break;
                case "--repository" when verb == "start": body["repository"] = next(); break;
                case "--by" when verb == "start": body["by"] = next(); break;
                case "--step" when verb is "start" or "add":
                    var spec = next();
                    var colon = spec.IndexOf(':');
                    var step = new JsonObject { ["id"] = colon < 0 ? spec : spec[..colon] };
                    if (colon >= 0) step["title"] = spec[(colon + 1)..];
                    steps.Add(step);
                    break;
                case "--run-tag" when verb is "start" or "add": runTag = next(); break;
                case "--parent" when verb is "add" or "report": body["parent"] = next(); break;
                case "--step" when verb == "report": body["step"] = next(); break;
                case "--state" when verb is "report" or "finish": body["state"] = next(); break;
                case "--done" when verb == "report": body["done"] = number(next(), "--done", errors); break;
                case "--total" when verb == "report":
                    var total = next();
                    body["total"] = total == "unknown" ? null : number(total, "--total", errors);
                    break;
                case "--unit" when verb == "report": body["unit"] = next(); break;
                case "--note" when verb == "report": body["note"] = next(); break;
                case "--title" when verb == "report": body["title"] = next(); break;
                case "--run-tag" when verb == "report": body["runTag"] = next(); break;
                case "--speak" when verb == "report": body["speak"] = true; break;
                case "--exit-code" when verb is "report" or "finish": body["exitCode"] = number(next(), "--exit-code", errors); break;
                case "--message" when verb is "report" or "finish": body["message"] = next(); break;
                case var flag when flag.StartsWith("--", StringComparison.Ordinal): errors.Add($"'{flag}' is not an option of progress {verb}"); break;
                case var positional when verb == "start" && name is null: name = positional; break;
                case var extra: errors.Add($"unexpected argument '{extra}'"); break;
            }
        }

        // A run tag on start or add is the tag of the step it follows: the last --step given.
        if (runTag is not null)
        {
            if (steps.Count == 0) errors.Add("--run-tag on start or add belongs to a --step");
            else steps[^1]!["runTag"] = runTag;
        }

        if (verb is "start" or "add" && steps.Count > 0) body["steps"] = steps;
        if (verb == "add" && steps.Count == 0) errors.Add("progress add needs a --step");
        if (verb == "start")
        {
            if (string.IsNullOrWhiteSpace(name)) errors.Add("progress start needs a name");
            body["name"] = name;
            if (id is not null) body["id"] = id;
            if (environment("CLAUDE_CODE_SESSION_ID") is { Length: > 0 } session) body["session"] = session;
        }
        else
        {
            id ??= environment(IdVariable);
            if (string.IsNullOrWhiteSpace(id)) errors.Add($"name the progress with --id, or export {IdVariable} from progress start");
        }

        return errors.Count > 0
            ? null
            : new Options(verb, id, url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination, body);
    }

    /// <summary>The entry point <c>Program.cs</c> calls. Always 0 once it has something to send: a script must not fail on a report.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.GetEnvironmentVariable, errors);
        if (options is null)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"critterstack progress: {error}");
            System.Console.Error.WriteLine(Usage);
            // A mistyped report is still never the script's failure; only no verb at all is a usage error.
            return args.Length < 2 ? 2 : 0;
        }

        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(5) };
        return await RunAsync(options, http, System.Console.Out, System.Console.Error);
    }

    /// <summary>Send one call. Separate from the entry point so a test can hand it an in-process client.</summary>
    public static async Task<int> RunAsync(Options options, HttpClient http, TextWriter output, TextWriter log)
    {
        var route = options.Verb switch
        {
            "start" => "api/progress",
            "add" => $"api/progress/{Uri.EscapeDataString(options.Id!)}/steps",
            "report" => $"api/progress/{Uri.EscapeDataString(options.Id!)}/report",
            _ => $"api/progress/{Uri.EscapeDataString(options.Id!)}/finish"
        };

        // Started with no answer, the script still needs an id for its later calls: its own, or one minted here.
        var fallbackId = options.Verb == "start"
            ? options.Id ?? ProgressHandler.MintId(options.Body["name"]?.GetValue<string>() ?? "progress")
            : options.Id;

        try
        {
            using var response = await http.PostAsJsonAsync(route, options.Body);
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                await log.WriteLineAsync($"critterstack progress {options.Verb}: not recorded ({(int)response.StatusCode}): {errorOf(text)}");
                if (options.Verb == "start") await output.WriteLineAsync(fallbackId);
                return 0;
            }

            if (options.Verb == "start")
            {
                var id = JsonNode.Parse(text)?["id"]?.GetValue<string>() ?? fallbackId;
                await output.WriteLineAsync(id);
            }

            return 0;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            await log.WriteLineAsync($"critterstack progress {options.Verb}: not recorded: no critterstack answered at {http.BaseAddress} ({e.Message})");
            if (options.Verb == "start") await output.WriteLineAsync(fallbackId);
            return 0;
        }
    }

    private static JsonNode? number(string value, string flag, List<string> errors)
    {
        if (int.TryParse(value, out var n)) return n;
        errors.Add($"{flag} takes a whole number, not '{value}'");
        return null;
    }

    private static string errorOf(string body)
    {
        try
        {
            return JsonNode.Parse(body)?["error"]?.GetValue<string>() ?? body;
        }
        catch (JsonException)
        {
            return body;
        }
    }
}
