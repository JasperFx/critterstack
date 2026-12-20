using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CritterStack.Coordination.Gates;

namespace CritterStack.Hosting;

/// <summary>
/// <c>critterstack events</c> (critterstack#32): the supervisor event stream from a script or a supervising agent, read as Server-Sent
/// Events (<c>GET /api/events/stream</c>) and printed one line per event, flushed, so it runs as a background process another tool
/// watches line by line (Claude Code's Monitor). Each line ends with the event's cursor, and <c>--since</c> resumes after one. It
/// reconnects quietly when the server restarts, from the last cursor it printed. <c>--kinds</c> prints only those kinds, and
/// <c>--until '&lt;predicate&gt;'</c> exits 0 at the first event that matches:
/// <c>critterstack events --plan net11 --until 'checks-passed|checks-failed pr=JasperFx/wolverine#6150'</c>.
/// Answered in <c>Program.cs</c> before any host is built. It only reads.
/// </summary>
public static class EventsCommand
{
    public const string Usage =
        "usage: critterstack events [--plan <slug>] [--type activity|need] [--since <cursor>] [--kinds <kind>[,<kind>...]]\n" +
        "                           [--until '<kind>[|<kind>...] [field=value...]'] [--pr <owner/name#n>] [--node <id>]\n" +
        "                           [--timeout <20m>] [--json] [--url <critterstack url>]";

    /// <summary>How long it waits before connecting again after the server went away.</summary>
    public static readonly TimeSpan ReconnectAfter = TimeSpan.FromSeconds(2);

    /// <summary>What <c>--until</c> waits for: one of <paramref name="Kinds"/>, and every field condition, <c>pr</c> and <c>node</c> included.</summary>
    public record Predicate(IReadOnlyList<string> Kinds, IReadOnlyDictionary<string, string> Fields);

    public record Options(string? Plan, string? Type, string? Since, Predicate? Until, IReadOnlyList<string> Kinds, TimeSpan? Timeout,
        bool Json, string Url);

    public static bool Matches(string[] args) => args is ["events", ..];

    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, List<string> errors)
    {
        string? plan = null, type = null, since = null, url = null, until = null, pr = null, node = null;
        var kinds = new List<string>();
        TimeSpan? timeout = null;
        var json = false;
        for (var i = 1; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--plan" when i + 1 < args.Count: plan = args[++i]; break;
                case "--type" when i + 1 < args.Count: type = args[++i]; break;
                case "--since" when i + 1 < args.Count: since = args[++i]; break;
                case "--kinds" when i + 1 < args.Count: kinds.AddRange(split(args[++i])); break;
                case "--until" when i + 1 < args.Count: until = args[++i]; break;
                case "--pr" when i + 1 < args.Count: pr = args[++i]; break;
                case "--node" when i + 1 < args.Count: node = args[++i]; break;
                case "--timeout" when i + 1 < args.Count:
                    var given = args[++i];
                    timeout = Durations.Parse(given);
                    if (timeout is null) errors.Add($"--timeout '{given}' is not a duration like 20m or 00:20:00");
                    break;
                case "--json": json = true; break;
                case "--url" when i + 1 < args.Count: url = args[++i]; break;
                case var flag when flag.StartsWith("--", StringComparison.Ordinal): errors.Add($"unknown or incomplete option '{flag}'"); break;
                case var extra: errors.Add($"unexpected argument '{extra}'"); break;
            }
        }

        if (pr is not null && !pr.Contains('#')) errors.Add($"--pr '{pr}' is not owner/name#n");
        var predicate = until is null ? null : ParsePredicate(until, errors);
        if ((pr is not null || node is not null) && predicate is null) errors.Add("--pr and --node narrow --until: give --until too");
        if (predicate is not null)
        {
            var fields = new Dictionary<string, string>(predicate.Fields, StringComparer.OrdinalIgnoreCase);
            if (pr is not null) fields["pr"] = pr;
            if (node is not null) fields["node"] = node;
            predicate = predicate with { Fields = fields };
        }

        return errors.Count > 0
            ? null
            : new Options(plan, type, since, predicate, kinds, timeout, json,
                url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination);
    }

    /// <summary>
    /// <c>kind[|kind…] [field=value…]</c>: the kinds (<c>|</c> or <c>,</c> between them) and conditions on the event's fields, each
    /// compared without case. <c>pr=owner/name#n</c> and <c>node=id</c> or <c>node=plan/id</c> read the event's PR and nodes.
    /// </summary>
    public static Predicate? ParsePredicate(string text, List<string> errors)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var kinds = new List<string>();
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            if (part.IndexOf('=') is > 0 and var at) fields[part[..at]] = part[(at + 1)..];
            else kinds.AddRange(split(part));
        }

        if (kinds.Count == 0)
        {
            errors.Add($"--until '{text}' names no kind: --until 'checks-passed|checks-failed pr=owner/name#n'");
            return null;
        }

        if (fields.TryGetValue("pr", out var pr) && !pr.Contains('#')) errors.Add($"--until's pr '{pr}' is not owner/name#n");
        return new Predicate(kinds, fields);
    }

    private static IEnumerable<string> split(string kinds) => kinds.Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The entry point <c>Program.cs</c> calls.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.GetEnvironmentVariable, errors);
        if (options is null)
        {
            foreach (var error in errors) Console.Error.WriteLine($"critterstack events: {error}");
            Console.Error.WriteLine(Usage);
            return 2;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        // The stream never ends on its own: no client timeout, only the token.
        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = Timeout.InfiniteTimeSpan };
        return await RunAsync(options, http, Console.Out, Console.Error, stop.Token);
    }

    /// <summary>
    /// 0 when <c>--until</c> met its event, or with no <c>--until</c> when the timeout or Ctrl+C ended it; 1 when <c>--until</c>'s
    /// time ran out. A server that goes away is reconnected to, from the last cursor, saying so once on stderr. Says the cursor to
    /// resume from as it stops. Separate from the entry point so a test can hand it an in-process client.
    /// </summary>
    public static async Task<int> RunAsync(Options options, HttpClient http, TextWriter output, TextWriter log, CancellationToken token = default,
        TimeSpan? reconnectAfter = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (options.Timeout is { } limit) deadline.CancelAfter(limit);
        var ct = deadline.Token;
        var cursor = options.Since;
        var away = false;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, StreamQuery(options));
                if (cursor is { Length: > 0 }) request.Headers.TryAddWithoutValidation("Last-Event-ID", cursor);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                {
                    await log.WriteLineAsync($"critterstack events: GET /api/events/stream answered {(int)response.StatusCode}: {Coordination.Refusals.ReasonIn(await response.Content.ReadAsStringAsync(ct))}");
                    return 1;
                }

                if (away) await log.WriteLineAsync("critterstack events: connected again");
                away = false;

                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
                string? id = null, data = null;
                while (await reader.ReadLineAsync(ct) is { } line)
                {
                    if (line.StartsWith("id:", StringComparison.Ordinal)) id = line[3..].Trim();
                    else if (line.StartsWith("data:", StringComparison.Ordinal)) data = (data is null ? "" : data + "\n") + line[5..].TrimStart();
                    else if (line.Length == 0 && data is not null)
                    {
                        var e = JsonNode.Parse(data);
                        data = null;
                        if (e is null) continue;
                        // A stored or ephemeral event's id is its cursor; a snapshot's is empty and moves nothing.
                        if (id is { Length: > 0 }) cursor = id;
                        id = null;

                        if (options.Kinds.Count == 0 || options.Kinds.Contains(kindOf(e), StringComparer.OrdinalIgnoreCase))
                        {
                            await output.WriteLineAsync(options.Json ? e.ToJsonString() : LineOf(e, cursor));
                            await output.FlushAsync(ct);
                        }

                        if (options.Until is { } until && Stops(until, e))
                        {
                            await log.WriteLineAsync($"critterstack events: {kindOf(e)} — resume with --since {cursor}");
                            return 0;
                        }
                    }
                }

                // The server closed the stream: it is restarting, most likely. Connect again from the last cursor.
                away = await goneAway(log, away, http, "closed the stream");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException)
            {
                away = await goneAway(log, away, http, e.Message);
            }

            try
            {
                await Task.Delay(reconnectAfter ?? ReconnectAfter, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        var resume = cursor is null ? "" : $" — resume with --since {cursor}";
        if (options.Until is { } waited && !token.IsCancellationRequested)
        {
            await log.WriteLineAsync($"critterstack events: no {string.Join(" or ", waited.Kinds)} within {Durations.Format(options.Timeout!.Value)}{resume}");
            return 1;
        }

        await log.WriteLineAsync($"critterstack events: stopped{resume}");
        return 0;
    }

    // Said once per outage, on stderr: a watcher reading stdout sees only events.
    private static async Task<bool> goneAway(TextWriter log, bool away, HttpClient http, string why)
    {
        if (!away) await log.WriteLineAsync($"critterstack events: no stream from {http.BaseAddress} ({why}); connecting again");
        return true;
    }

    /// <summary>The stream's address: the plan and type filters ride the query, the cursor the <c>Last-Event-ID</c> header.</summary>
    public static string StreamQuery(Options options)
    {
        var query = new List<string>();
        if (options.Plan is { Length: > 0 } plan) query.Add($"plan={Uri.EscapeDataString(plan)}");
        if (options.Type is { Length: > 0 } type) query.Add($"type={Uri.EscapeDataString(type)}");
        return "api/events/stream" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
    }

    /// <summary>Whether an event is the one <c>--until</c> waits for: one of its kinds, and every field it names. A snapshot describes the
    /// present and never stops the wait.</summary>
    public static bool Stops(Predicate until, JsonNode e)
    {
        if (e["type"]?.GetValue<string>() == "snapshot") return false;
        if (!until.Kinds.Contains(kindOf(e), StringComparer.OrdinalIgnoreCase)) return false;

        foreach (var (field, wanted) in until.Fields)
        {
            var matches = field.ToLowerInvariant() switch
            {
                "pr" => string.Equals(prOf(e), wanted, StringComparison.OrdinalIgnoreCase),
                "node" => nodesOf(e).Any(x => x.Node == wanted || $"{x.Plan}/{x.Node}" == wanted),
                "plan" => nodesOf(e).Any(x => x.Plan == wanted)
                          || (e["plans"]?.AsArray().Any(x => x?.GetValue<string>() == wanted) ?? false),
                _ => e[field] is JsonValue value && string.Equals(value.ToString(), wanted, StringComparison.OrdinalIgnoreCase)
            };
            if (!matches) return false;
        }

        return true;
    }

    /// <summary>
    /// One terse line: <c>checks-failed net11/wolverine-tfm JasperFx/wolverine#5475 CI failed at 9c2e41b  @1843.27.3fa9c2d1</c>, the
    /// kind, the plan nodes (<c>-</c> for none), the summary, and the cursor to resume after it.
    /// </summary>
    public static string LineOf(JsonNode e, string? cursor)
    {
        var nodes = nodesOf(e).Select(x => $"{x.Plan}/{x.Node}").ToList();
        var where = nodes.Count == 0 ? "-" : string.Join(",", nodes);
        var summary = (e["summary"]?.GetValue<string>() ?? "").Replace('\n', ' ');
        return $"{kindOf(e)} {where} {summary}{(cursor is { Length: > 0 } ? $"  @{cursor}" : "")}";
    }

    private static string kindOf(JsonNode e) => e["kind"]?.GetValue<string>() ?? e["type"]?.GetValue<string>() ?? "";

    private static string? prOf(JsonNode e)
        => e["repository"] is { } repository && e["pr"] is { } number ? $"{repository.GetValue<string>()}#{number.GetValue<int>()}" : null;

    private static IEnumerable<(string? Plan, string? Node)> nodesOf(JsonNode e)
        => e["nodes"]?.AsArray().Select(x => (x?["plan"]?.GetValue<string>(), x?["node"]?.GetValue<string>())) ?? [];
}
