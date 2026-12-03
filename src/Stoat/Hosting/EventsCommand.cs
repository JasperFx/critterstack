using System.Text.Json;
using System.Text.Json.Nodes;
using Stoat.Coordination.Gates;

namespace Stoat.Hosting;

/// <summary>
/// <c>critterstack events</c> (critterstack#32): the supervisor event stream from a script, one JSON event per line, by the
/// long poll (<c>GET /api/events</c>) with the cursor it hands back, so nothing is missed between two waits. With
/// <c>--until &lt;kind&gt;[,&lt;kind&gt;…]</c> it stops at the first event of one of those kinds (narrowed by <c>--pr</c> and
/// <c>--node</c>), which covers "wake me when this PR's CI finishes":
/// <c>critterstack events --plan net11 --pr JasperFx/wolverine#6150 --until checks-passed,checks-failed</c>.
/// Answered in <c>Program.cs</c> before any host is built. It only reads.
/// </summary>
public static class EventsCommand
{
    public const string Usage =
        "usage: critterstack events [--plan <slug>] [--type activity|need] [--since <cursor>] [--until <kind>[,<kind>...]]\n" +
        "                           [--pr <owner/name#n>] [--node <id>] [--timeout <20m>] [--text] [--url <critterstack url>]";

    /// <summary>How long one long poll waits: the server's cap (<c>CritterStack:AwaitEventsSeconds</c>, 240 by default).</summary>
    public const int WaitSeconds = 240;

    public record Options(string? Plan, string? Type, string? Since, IReadOnlyList<string> Until, string? Pr, string? Node,
        TimeSpan? Timeout, bool Text, string Url);

    public static bool Matches(string[] args) => args is ["events", ..];

    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, List<string> errors)
    {
        string? plan = null, type = null, since = null, pr = null, node = null, url = null;
        var until = new List<string>();
        TimeSpan? timeout = null;
        var text = false;
        for (var i = 1; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--plan" when i + 1 < args.Count: plan = args[++i]; break;
                case "--type" when i + 1 < args.Count: type = args[++i]; break;
                case "--since" when i + 1 < args.Count: since = args[++i]; break;
                case "--until" when i + 1 < args.Count:
                    until.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case "--pr" when i + 1 < args.Count: pr = args[++i]; break;
                case "--node" when i + 1 < args.Count: node = args[++i]; break;
                case "--timeout" when i + 1 < args.Count:
                    var given = args[++i];
                    timeout = Durations.Parse(given);
                    if (timeout is null) errors.Add($"--timeout '{given}' is not a duration like 20m or 00:20:00");
                    break;
                case "--text": text = true; break;
                case "--url" when i + 1 < args.Count: url = args[++i]; break;
                case var flag when flag.StartsWith("--", StringComparison.Ordinal): errors.Add($"unknown or incomplete option '{flag}'"); break;
                case var extra: errors.Add($"unexpected argument '{extra}'"); break;
            }
        }

        if (pr is not null && !pr.Contains('#')) errors.Add($"--pr '{pr}' is not owner/name#n");

        return errors.Count > 0
            ? null
            : new Options(plan, type, since, until, pr, node, timeout, text,
                url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? StoatHostUrls.Coordination);
    }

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

        using var http = new HttpClient
        {
            BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(WaitSeconds + 30)
        };
        return await RunAsync(options, http, Console.Out, Console.Error, WaitSeconds, stop.Token);
    }

    /// <summary>
    /// 0 when <c>--until</c> met its event, or with no <c>--until</c> when the timeout or Ctrl+C ended it; 1 when <c>--until</c> timed
    /// out or the server did not answer. Says the cursor to resume from as it stops. Separate from the entry point so a test can
    /// hand it an in-process client and a short wait.
    /// </summary>
    public static async Task<int> RunAsync(Options options, HttpClient http, TextWriter output, TextWriter log, int waitSeconds,
        CancellationToken token = default)
    {
        var deadline = options.Timeout is { } limit ? DateTimeOffset.UtcNow + limit : (DateTimeOffset?)null;
        var cursor = options.Since;

        try
        {
            while (!token.IsCancellationRequested)
            {
                var left = deadline is { } d ? d - DateTimeOffset.UtcNow : (TimeSpan?)null;
                if (left is { } l && l <= TimeSpan.Zero) break;

                var wait = left is { } remaining ? Math.Min(waitSeconds, Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))) : waitSeconds;
                using var response = await http.GetAsync(Query(options, cursor, wait), token);
                var body = await response.Content.ReadAsStringAsync(token);
                if (!response.IsSuccessStatusCode)
                {
                    await log.WriteLineAsync($"critterstack events: GET /api/events answered {(int)response.StatusCode}: {body}");
                    return 1;
                }

                var page = JsonNode.Parse(body)!;
                cursor = page["cursor"]?.GetValue<string>() ?? cursor;

                foreach (var e in page["events"]?.AsArray() ?? [])
                {
                    if (e is null) continue;
                    await output.WriteLineAsync(options.Text ? TextOf(e) : e.ToJsonString());
                    if (Stops(options, e))
                    {
                        await output.FlushAsync(token);
                        await log.WriteLineAsync($"critterstack events: {e["kind"]?.GetValue<string>()} — resume with --since {cursor}");
                        return 0;
                    }
                }

                await output.FlushAsync(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Ctrl+C: stopping is what was asked.
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            await log.WriteLineAsync($"critterstack events: no answer from critterstack at {http.BaseAddress} ({e.Message})");
            return 1;
        }

        var resume = cursor is null ? "" : $" — resume with --since {cursor}";
        if (options.Until.Count > 0 && !token.IsCancellationRequested)
        {
            await log.WriteLineAsync($"critterstack events: no {string.Join(" or ", options.Until)} within {Durations.Format(options.Timeout!.Value)}{resume}");
            return 1;
        }

        await log.WriteLineAsync($"critterstack events: stopped{resume}");
        return 0;
    }

    /// <summary>The long poll's address for one wait.</summary>
    public static string Query(Options options, string? cursor, int wait)
    {
        var query = new List<string> { $"wait={wait}" };
        if (cursor is { Length: > 0 }) query.Add($"since={Uri.EscapeDataString(cursor)}");
        if (options.Plan is { Length: > 0 } plan) query.Add($"plan={Uri.EscapeDataString(plan)}");
        if (options.Type is { Length: > 0 } type) query.Add($"type={Uri.EscapeDataString(type)}");
        return "api/events?" + string.Join("&", query);
    }

    /// <summary>Whether an event is the one <c>--until</c> waits for: one of its kinds, about the <c>--pr</c> and the <c>--node</c> when
    /// given. A snapshot describes the present and never stops the wait.</summary>
    public static bool Stops(Options options, JsonNode e)
    {
        if (options.Until.Count == 0 || e["type"]?.GetValue<string>() == "snapshot") return false;
        if (!options.Until.Contains(e["kind"]?.GetValue<string>() ?? "", StringComparer.OrdinalIgnoreCase)) return false;

        if (options.Pr is { } pr)
        {
            var said = e["repository"] is { } repository && e["pr"] is { } number ? $"{repository.GetValue<string>()}#{number.GetValue<int>()}" : null;
            if (!string.Equals(said, pr, StringComparison.OrdinalIgnoreCase)) return false;
        }

        if (options.Node is { } node)
        {
            var nodes = e["nodes"]?.AsArray().Select(x => (Plan: x?["plan"]?.GetValue<string>(), Node: x?["node"]?.GetValue<string>())) ?? [];
            if (!nodes.Any(x => x.Node == node || $"{x.Plan}/{x.Node}" == node)) return false;
        }

        return true;
    }

    /// <summary>One line a person reads: when, the kind and the summary.</summary>
    public static string TextOf(JsonNode e)
        => $"{e["at"]?.GetValue<string>()}  {e["kind"]?.GetValue<string>(),-20} {e["summary"]?.GetValue<string>()}";
}
