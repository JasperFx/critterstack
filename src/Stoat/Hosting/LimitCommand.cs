using System.Net.Http.Json;

namespace Stoat.Hosting;

/// <summary>
/// <c>stoat limit</c> (stoat#197): a script brackets a gate with a hold. Answered before any host is built, like <c>gate exec</c>, because it is one HTTP call.
/// <code>
/// stoat limit --machine 0 --reason "PushGate"
/// ./build.sh DockerReset PushGate
/// stoat limit --machine release
/// </code>
/// </summary>
public static class LimitCommand
{
    public const string Usage = "usage: stoat limit (--machine | <owner/name>) (<n> | clear | release) [--reason <why>] [--by <name>] [--url <stoat>]";

    public record Options(string? Repository, int? Limit, bool Release, string? Reason, string By, string Url);

    public static bool Matches(string[] args) => args.Length >= 1 && args[0] == "limit";

    public static Options? Parse(IReadOnlyList<string> args, string by, List<string> errors)
    {
        string? repository = null, reason = null, value = null, url = null;
        var machine = false;

        for (var i = 1; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--machine": machine = true; break;
                case "--reason" when i + 1 < args.Count: reason = args[++i]; break;
                case "--by" when i + 1 < args.Count: by = args[++i]; break;
                case "--url" when i + 1 < args.Count: url = args[++i]; break;
                default:
                    if (!machine && repository is null && args[i].Contains('/')) repository = args[i];
                    else if (value is null) value = args[i];
                    else errors.Add($"'{args[i]}' is not an argument here");
                    break;
            }
        }

        if (machine == (repository is not null)) errors.Add("say --machine or a repository, one of them");
        if (value is null) errors.Add("say the limit: a number, clear or release");

        int? limit = null;
        if (value is not (null or "clear" or "release"))
        {
            if (int.TryParse(value, out var parsed) && parsed >= 0) limit = parsed;
            else errors.Add($"'{value}' is not a limit: a number, clear or release");
        }

        return errors.Count > 0 ? null : new Options(repository, limit, value == "release", reason, by, url ?? "http://localhost:5526");
    }

    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.UserName, errors);
        if (options is null)
        {
            foreach (var error in errors) await System.Console.Error.WriteLineAsync($"stoat limit: {error}");
            await System.Console.Error.WriteLineAsync(Usage);
            return 2;
        }

        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(10) };
        return await RunAsync(options, http, System.Console.Out);
    }

    public static async Task<int> RunAsync(Options options, HttpClient http, TextWriter log)
    {
        var where = options.Repository ?? "the machine";
        try
        {
            using var response = await http.PutAsJsonAsync("api/plans/limits", new { options.Repository, options.Limit, options.Release, options.Reason, options.By });
            if (!response.IsSuccessStatusCode)
            {
                await log.WriteLineAsync($"stoat limit: Stoat refused it ({(int)response.StatusCode}): {await response.Content.ReadAsStringAsync()}");
                return 1;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // A hold that did not land must not read as one that did: a script bracketing a gate has to stop here.
            await log.WriteLineAsync($"stoat limit: could not reach Stoat at {http.BaseAddress} ({e.Message}), so nothing is held");
            return 1;
        }

        await log.WriteLineAsync(options.Release ? $"{where}: released"
            : options.Limit is { } limit ? limit == 0 ? $"{where}: on hold. Work already running carries on." : $"{where}: limit {limit}"
            : $"{where}: no limit");
        return 0;
    }
}
