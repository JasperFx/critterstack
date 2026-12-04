using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CritterStack.Coordination;
using CritterStack.Coordination.Gates;

namespace CritterStack.Hosting;

/// <summary>
/// <c>critterstack plan &lt;verb&gt;</c> (critterstack#43): a plan is edited only through the MCP tools or this command, which
/// calls the running server's REST routes (<c>--url</c>, else <c>CRITTERSTACK_URL</c>, else <c>http://localhost:5525</c>). There is
/// no plans folder: a plan file is imported with <c>critterstack plan import</c>. Answered in <c>Program.cs</c> before any host is
/// built. It prints the server's answer, warnings included, and exits 1 on a refusal or when no server answers.
/// </summary>
/// <remarks>
/// A node is written as it is in a plan document (YAML, the same keys), as an argument, with <c>--file</c>, or <c>-</c> for standard
/// input. Every write records <c>--by</c>, else the user's name. Nothing here starts work.
/// </remarks>
public static class PlanCommand
{
    public const string Usage =
        """
        usage: critterstack plan <verb> ... [--url <critterstack url>] [--by <who>] [--json]
          list                                         the active plans
          create <slug> [--title <t>] [--anchor <org/repo#n>] [--repo <alias>=<org/name>]... [--branch <b>]
          import <file>... [--checkout <dir>]          create or diff each plan document in; an unchanged one records nothing
          export <slug> [--output <file>]              the plan as a YAML document
          add-node <slug> (<node yaml> | --file <f> | -) [--checkout <dir>]
          change-node <slug> <id> (<node yaml> | --file <f> | -) [--checkout <dir>]   replaces the node whole
          remove-node <slug> <id>
          link <slug> <node> <depends-on>              <depends-on> may be <plan>/<node> in another plan
          unlink <slug> <node> <depends-on>
          bind <slug> <node> (--issue <n> | --pr <n>) [--repo <alias or org/name>]
          archive <slug>
        """;

    public static readonly string[] Verbs =
        ["list", "create", "import", "export", "add-node", "change-node", "remove-node", "link", "unlink", "bind", "archive"];

    public record Options(
        string Verb,
        IReadOnlyList<string> Positional,
        string Url,
        string By,
        bool Json,
        string? Title = null,
        string? Anchor = null,
        IReadOnlyDictionary<string, string>? Repos = null,
        string? Branch = null,
        string? Checkout = null,
        string? Output = null,
        string? File = null,
        int? Issue = null,
        int? Pr = null,
        string? Repo = null);

    public static bool Matches(string[] args) => args is ["plan", ..];

    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, string user, List<string> errors)
    {
        var positional = new List<string>();
        var repos = new Dictionary<string, string>(StringComparer.Ordinal);
        string? url = null, by = null, title = null, anchor = null, branch = null, checkout = null, output = null, file = null, repo = null;
        int? issue = null, pr = null;
        var json = false;

        int? number(string flag, string text)
        {
            if (int.TryParse(text, out var n) && n > 0) return n;
            errors.Add($"{flag} '{text}' is not a number");
            return null;
        }

        for (var i = 1; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--url" when i + 1 < args.Count: url = args[++i]; break;
                case "--by" when i + 1 < args.Count: by = args[++i]; break;
                case "--json": json = true; break;
                case "--title" when i + 1 < args.Count: title = args[++i]; break;
                case "--anchor" when i + 1 < args.Count: anchor = args[++i]; break;
                case "--branch" when i + 1 < args.Count: branch = args[++i]; break;
                case "--checkout" when i + 1 < args.Count: checkout = Path.GetFullPath(args[++i]); break;
                case "--output" or "-o" when i + 1 < args.Count: output = args[++i]; break;
                case "--file" when i + 1 < args.Count: file = args[++i]; break;
                case "--issue" when i + 1 < args.Count: issue = number("--issue", args[++i]); break;
                case "--pr" when i + 1 < args.Count: pr = number("--pr", args[++i]); break;
                case "--repo" when i + 1 < args.Count:
                    var value = args[++i];
                    if (value.Split('=', 2) is [var alias, var name] && alias.Length > 0 && name.Length > 0) repos[alias] = name;
                    else repo = value;
                    break;
                case var flag when flag.StartsWith("--", StringComparison.Ordinal): errors.Add($"unknown or incomplete option '{flag}'"); break;
                default: positional.Add(args[i]); break;
            }
        }

        if (positional.Count == 0)
        {
            errors.Add($"say what to do: {string.Join(", ", Verbs)}");
            return null;
        }

        var verb = positional[0];
        positional.RemoveAt(0);
        if (!Verbs.Contains(verb))
        {
            errors.Add($"'{verb}' is not one of: {string.Join(", ", Verbs)}");
            return null;
        }

        var node = file is not null ? 0 : 1;
        var (least, most) = verb switch
        {
            "list" => (0, 0),
            "create" or "export" or "archive" => (1, 1),
            "import" => (1, int.MaxValue),
            "add-node" => (1 + node, 1 + node),
            "change-node" => (2 + node, 2 + node),
            "remove-node" or "bind" => (2, 2),
            "link" or "unlink" => (3, 3),
            _ => (0, 0)
        };
        if (positional.Count < least || positional.Count > most)
            errors.Add($"plan {verb} takes {(least == most ? $"{least}" : most == int.MaxValue ? $"at least {least}" : $"{least} to {most}")} argument{(most == 1 ? "" : "s")}, not {positional.Count}");
        if (verb == "bind" && issue is null == pr is null) errors.Add("plan bind takes --issue <n> or --pr <n>");
        if (repo is not null && verb != "bind") errors.Add($"--repo '{repo}' is <alias>=<org/name> here");
        if (repos.Count > 0 && verb != "create") errors.Add("--repo <alias>=<org/name> is for plan create");

        return errors.Count > 0
            ? null
            : new Options(verb, positional, url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination,
                string.IsNullOrWhiteSpace(by) ? user : by, json, title, anchor, repos.Count > 0 ? repos : null, branch, checkout, output, file,
                issue, pr, repo);
    }

    /// <summary>The entry point <c>Program.cs</c> calls.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.GetEnvironmentVariable, Environment.UserName, errors);
        if (options is null)
        {
            foreach (var error in errors) Console.Error.WriteLine($"critterstack plan: {error}");
            Console.Error.WriteLine(Usage);
            return 2;
        }

        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        return await RunAsync(options, http, Console.Out, Console.Error, Console.In);
    }

    /// <summary>Separate from the entry point so a test can hand it an in-process client.</summary>
    public static async Task<int> RunAsync(Options options, HttpClient http, TextWriter output, TextWriter log, TextReader? input = null,
        CancellationToken token = default)
    {
        try
        {
            return options.Verb switch
            {
                "list" => await listAsync(options, http, output, log, token),
                "import" => await importAsync(options, http, output, log, token),
                "export" => await exportAsync(options, http, output, log, token),
                _ => await writeAsync(options, http, output, log, input, token)
            };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            await log.WriteLineAsync($"critterstack plan: no answer from critterstack at {http.BaseAddress} ({e.Message})");
            return 1;
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string slug(string text) => Uri.EscapeDataString(text);

    private static async Task<int> listAsync(Options options, HttpClient http, TextWriter output, TextWriter log, CancellationToken token)
    {
        using var response = await http.GetAsync("api/plans", token);
        var body = await response.Content.ReadAsStringAsync(token);
        if (!response.IsSuccessStatusCode) return await refusedAsync(options, response.StatusCode, body, output, log);
        if (options.Json)
        {
            await output.WriteLineAsync(body);
            return 0;
        }

        var plans = JsonNode.Parse(body)?.AsArray() ?? [];
        if (plans.Count == 0) await output.WriteLineAsync("no plans: critterstack plan create <slug>, or critterstack plan import <file>");
        foreach (var plan in plans.OrderBy(x => x?["slug"]?.GetValue<string>(), StringComparer.Ordinal))
        {
            var valid = plan?["valid"]?.GetValue<bool>() != false;
            await output.WriteLineAsync($"{plan?["slug"]?.GetValue<string>(),-32} {plan?["nodes"]?.GetValue<int>(),4} nodes  " +
                                        $"{plan?["title"]?.GetValue<string>()}{(valid ? "" : "  (has document errors)")}");
        }

        return 0;
    }

    private static async Task<int> exportAsync(Options options, HttpClient http, TextWriter output, TextWriter log, CancellationToken token)
    {
        var name = options.Positional[0];
        using var response = await http.GetAsync($"api/plans/{slug(name)}/export", token);
        var yaml = await response.Content.ReadAsStringAsync(token);
        if (response.StatusCode == HttpStatusCode.NotFound || (response.IsSuccessStatusCode && yaml.Length == 0))
        {
            await log.WriteLineAsync($"critterstack plan export: no plan '{name}' (critterstack plan list shows what exists)");
            return 1;
        }

        if (!response.IsSuccessStatusCode) return await refusedAsync(options, response.StatusCode, yaml, output, log);

        if (options.Output is { } file)
        {
            await File.WriteAllTextAsync(file, yaml, token);
            await log.WriteLineAsync($"critterstack plan export: wrote {name} to {file}");
        }
        else
        {
            await output.WriteAsync(yaml);
        }

        return 0;
    }

    private static async Task<int> importAsync(Options options, HttpClient http, TextWriter output, TextWriter log, CancellationToken token)
    {
        var failed = 0;
        foreach (var file in options.Positional)
        {
            if (!File.Exists(file))
            {
                await log.WriteLineAsync($"{file}: no such file");
                failed++;
                continue;
            }

            var yaml = await File.ReadAllTextAsync(file, token);
            var parsed = PlanParser.Parse(yaml);
            if (!parsed.Succeeded)
            {
                await log.WriteLineAsync($"{file}: not imported");
                foreach (var error in parsed.Errors) await log.WriteLineAsync($"  ✕ {error}");
                failed++;
                continue;
            }

            var name = parsed.Document!.Plan;
            var query = $"?by={Uri.EscapeDataString(options.By)}" + (options.Checkout is { } checkout ? $"&checkout={Uri.EscapeDataString(checkout)}" : "");
            using var response = await http.PutAsync($"api/plans/{slug(name)}{query}", new StringContent(yaml, Encoding.UTF8, "application/x-yaml"), token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
            {
                await log.WriteLineAsync($"{file}: plan {name} not imported");
                foreach (var error in errorsOf(body)) await log.WriteLineAsync($"  ✕ {error}");
                failed++;
                continue;
            }

            if (options.Json)
            {
                await output.WriteLineAsync(body);
                continue;
            }

            var answer = JsonNode.Parse(body);
            var recorded = answer?["eventsRecorded"]?.GetValue<int>() ?? 0;
            await output.WriteLineAsync($"{file}: plan {name} {(recorded == 0 ? "unchanged, nothing recorded" : $"imported, {recorded} event{(recorded == 1 ? "" : "s")} recorded")}");
            foreach (var warning in warningsOf(answer)) await output.WriteLineAsync($"  ⚠ {warning}");
        }

        return failed > 0 ? 1 : 0;
    }

    private static async Task<int> writeAsync(Options options, HttpClient http, TextWriter output, TextWriter log, TextReader? input,
        CancellationToken token)
    {
        var p = options.Positional;
        var by = Uri.EscapeDataString(options.By);
        HttpRequestMessage request;
        string what;

        switch (options.Verb)
        {
            case "create":
                request = post("api/plans", new { slug = p[0], title = options.Title, anchor = options.Anchor, repos = options.Repos, branch = options.Branch, by = options.By });
                what = $"plan {p[0]} created";
                break;
            case "add-node" or "change-node":
            {
                var text = options.File is { } file ? await File.ReadAllTextAsync(file, token)
                    : p[^1] == "-" ? await (input ?? TextReader.Null).ReadToEndAsync(token)
                    : p[^1];
                var errors = new List<string>();
                if (PlanParser.ParseNodeSpec(text, errors) is not { } node)
                {
                    foreach (var error in errors) await log.WriteLineAsync($"critterstack plan {options.Verb}: {error}");
                    return 2;
                }

                if (options.Verb == "add-node")
                {
                    request = post($"api/plans/{slug(p[0])}/nodes", new { node, by = options.By, checkout = options.Checkout });
                    what = $"node {node.Id} added to {p[0]}";
                }
                else
                {
                    node.Id ??= p[1];
                    request = new HttpRequestMessage(HttpMethod.Put, $"api/plans/{slug(p[0])}/nodes/{slug(p[1])}")
                    {
                        Content = JsonContent.Create(new { node, by = options.By, checkout = options.Checkout }, options: Json)
                    };
                    what = $"node {p[1]} of {p[0]} replaced";
                }

                break;
            }
            case "remove-node":
                request = new HttpRequestMessage(HttpMethod.Delete, $"api/plans/{slug(p[0])}/nodes/{slug(p[1])}?by={by}");
                what = $"node {p[1]} removed from {p[0]}";
                break;
            case "link":
                request = post($"api/plans/{slug(p[0])}/nodes/{slug(p[1])}/depends-on", new { dependsOn = p[2], by = options.By });
                what = $"{p[1]} of {p[0]} depends on {p[2]}";
                break;
            case "unlink":
                request = new HttpRequestMessage(HttpMethod.Delete,
                    $"api/plans/{slug(p[0])}/nodes/{slug(p[1])}/depends-on?dependsOn={Uri.EscapeDataString(p[2])}&by={by}");
                what = $"{p[1]} of {p[0]} no longer depends on {p[2]}";
                break;
            case "bind":
                request = post($"api/plans/{slug(p[0])}/nodes/{slug(p[1])}/bind", new { repo = options.Repo, issue = options.Issue, pr = options.Pr, by = options.By });
                what = $"node {p[1]} of {p[0]} bound to {(options.Issue is { } issue ? $"issue #{issue}" : $"PR #{options.Pr}")}";
                break;
            case "archive":
                request = new HttpRequestMessage(HttpMethod.Delete, $"api/plans/{slug(p[0])}?by={by}");
                what = $"plan {p[0]} archived";
                break;
            default:
                await log.WriteLineAsync($"critterstack plan: '{options.Verb}' is not one of: {string.Join(", ", Verbs)}");
                return 2;
        }

        using (request)
        {
            using var response = await http.SendAsync(request, token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode) return await refusedAsync(options, response.StatusCode, body, output, log);

            if (options.Json)
            {
                await output.WriteLineAsync(body);
                return 0;
            }

            var answer = JsonNode.Parse(body);
            var recorded = answer?["eventsRecorded"]?.GetValue<int>();
            await output.WriteLineAsync(recorded == 0 ? $"nothing changed: {what} already" : $"{what}{(recorded is { } n ? $" ({n} event{(n == 1 ? "" : "s")} recorded)" : "")}");
            foreach (var warning in warningsOf(answer)) await output.WriteLineAsync($"  ⚠ {warning}");
            return 0;
        }

        static HttpRequestMessage post(string route, object body)
            => new(HttpMethod.Post, route) { Content = JsonContent.Create(body, options: Json) };
    }

    private static async Task<int> refusedAsync(Options options, HttpStatusCode status, string body, TextWriter output, TextWriter log)
    {
        if (options.Json) await output.WriteLineAsync(body);
        var errors = errorsOf(body);
        if (errors.Count == 0) errors = [$"the server answered {(int)status}{(body.Length > 0 ? $": {body}" : "")}"];
        foreach (var error in errors) await log.WriteLineAsync($"critterstack plan {options.Verb}: {error}");
        return 1;
    }

    private static IReadOnlyList<string> errorsOf(string body)
    {
        try
        {
            return JsonNode.Parse(body)?["errors"]?.AsArray().Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IEnumerable<string> warningsOf(JsonNode? answer)
        => answer?["warnings"]?.AsArray().Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0) ?? [];
}
