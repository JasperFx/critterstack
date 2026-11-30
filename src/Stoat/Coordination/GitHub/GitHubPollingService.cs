using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Stoat.Coordination.GitHub;

/// <summary>
/// The real <see cref="IGitHubQueryClient"/>: GitHub's GraphQL endpoint with a bearer token
/// resolved from <c>Stoat:GitHubToken</c> configuration, then <c>GITHUB_TOKEN</c>, then
/// <c>GH_TOKEN</c>, then <c>gh auth token</c> (stoat#168). Null token means "not configured" — the
/// polling service handles that.
/// </summary>
public sealed class GitHubQueryClient : IGitHubQueryClient
{
    public const string TokenVariable = "GITHUB_TOKEN";
    public const string GhCliTokenVariable = "GH_TOKEN";

    private readonly HttpClient _http;

    public GitHubQueryClient(HttpClient http, string token)
    {
        _http = http;
        _http.BaseAddress ??= new Uri("https://api.github.com/");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("bobcat-monitor");
    }

    /// <summary>
    /// The token, or null. With none configured, the GitHub CLI's own (stoat#168): a server restarted from a shell
    /// without <c>GITHUB_TOKEN</c> used to idle silently while every issue node read unknown. <c>Stoat:GitHubTokenFromGh</c>
    /// false turns that off, which the spec hosts do, so a suite never reads the box's real GitHub.
    /// </summary>
    public static string? ResolveToken(IConfiguration configuration, Func<string?>? ghCli = null, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return configuration["Stoat:GitHubToken"]
               ?? environment(TokenVariable)
               ?? environment(GhCliTokenVariable)
               ?? (configuration.GetValue("Stoat:GitHubTokenFromGh", true) ? (ghCli ?? GhCliToken)() : null);
    }

    /// <summary><c>gh auth token</c>, or null: no gh, not signed in, or no answer in five seconds.</summary>
    public static string? GhCliToken()
    {
        try
        {
            using var gh = Process.Start(new ProcessStartInfo("gh", "auth token")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            });
            if (gh is null) return null;

            var output = gh.StandardOutput.ReadToEndAsync();
            if (!gh.WaitForExit(5000))
            {
                gh.Kill();
                return null;
            }

            return gh.ExitCode == 0 && output.Result.Trim() is { Length: > 0 } token ? token : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    public async Task<string> PostQueryAsync(string query, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { query });
        using var response = await _http.PostAsync(
            "graphql", new StringContent(body, Encoding.UTF8, "application/json"), ct);

        var payload = await response.Content.ReadAsStringAsync(ct);
        string? header(string name) => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
        if (GitHubRateLimit.SpentUntil((int)response.StatusCode, header("x-ratelimit-remaining"), header("x-ratelimit-reset"),
                header("retry-after"), payload, DateTimeOffset.UtcNow) is { } until)
        {
            throw new GitHubRateLimitedException(until);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub GraphQL returned {(int)response.StatusCode}: {payload}");
        }

        return payload;
    }

    /// <summary>
    /// A job log redirects to a short-lived blob URL; <see cref="HttpClient"/> follows it and drops the bearer token on
    /// the way, which is what the blob host wants. The whole log is read so its tail can be taken; 404 and 410 (gone,
    /// expired) answer null.
    /// </summary>
    public async Task<string?> GetTextAsync(string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(path, ct);
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone) return null;
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub returned {(int)response.StatusCode} for {path}");
        }

        return await response.Content.ReadAsStringAsync(ct);
    }
}

/// <summary>GitHub said the token's rate limit is spent (stoat#168): nothing answers until <see cref="ResetAt"/>.</summary>
public sealed class GitHubRateLimitedException(DateTimeOffset resetAt)
    : Exception($"GitHub's rate limit is spent until {resetAt:u}")
{
    public DateTimeOffset ResetAt { get; } = resetAt;
}

/// <summary>Reading a spent rate limit off GitHub's answer (stoat#168). Pure, so it is tested without GitHub.</summary>
public static class GitHubRateLimit
{
    /// <summary>A pause is never shorter than this, so a reset stamped in the past (clock skew) cannot become a tight loop.</summary>
    public static readonly TimeSpan MinimumPause = TimeSpan.FromMinutes(1);

    /// <summary>
    /// When the limit resets, or null when the answer is not a spent limit. GraphQL answers a spent primary limit 200 with
    /// a <c>RATE_LIMITED</c> error; REST and the secondary limits answer 403 or 429 with <c>x-ratelimit-remaining: 0</c>
    /// or a <c>retry-after</c>. The reset is <c>retry-after</c> seconds, else <c>x-ratelimit-reset</c> (epoch seconds).
    /// </summary>
    public static DateTimeOffset? SpentUntil(int status, string? remaining, string? reset, string? retryAfter, string payload, DateTimeOffset now)
    {
        // A secondary limit (stoat#151) is a 403 whose body says so, often with points still left on the primary one.
        var limited = payload.Contains("\"RATE_LIMITED\"", StringComparison.Ordinal)
                      || (status is 403 or 429 && (remaining == "0" || retryAfter is not null
                                                   || payload.Contains("secondary rate limit", StringComparison.OrdinalIgnoreCase)));
        if (!limited) return null;

        var until = int.TryParse(retryAfter, out var seconds) ? now.AddSeconds(seconds)
            : long.TryParse(reset, out var epoch) ? DateTimeOffset.FromUnixTimeSeconds(epoch)
            : now;
        return until < now + MinimumPause ? now + MinimumPause : until;
    }
}

/// <summary>
/// Periodic sweeps, default 60s (<c>Stoat:GitHubPollSeconds</c>). Without a token the
/// service logs one warning and idles — the same grace as the publisher's ping probe: a
/// monitor with no GitHub access still does everything else, and node statuses render as
/// unknown rather than wrong.
/// </summary>
public class GitHubPollingService : BackgroundService
{
    private readonly GitHubPoller? _poller;
    private readonly GitHubSweepHealth? _health;
    private readonly TimeSpan _interval;
    private readonly ILogger<GitHubPollingService> _logger;

    public GitHubPollingService(IServiceProvider services, IConfiguration configuration, ILogger<GitHubPollingService> logger)
    {
        _logger = logger;
        _interval = TimeSpan.FromSeconds(configuration.GetValue("Stoat:GitHubPollSeconds", 60d));
        _poller = services.GetService<GitHubPoller>();
        _health = services.GetService<GitHubSweepHealth>();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_poller is null)
        {
            // Said on every node that has never been observed, not only here, where nobody reads it (stoat#168).
            _health?.Unconfigured();
            _logger.LogWarning(
                "No GitHub token found ({Config}, {Env}, {GhEnv}, or a signed-in `gh auth login`) — issue and PR nodes will read unknown until one is set and critterstack restarts",
                "CritterStack:GitHubToken", GitHubQueryClient.TokenVariable, GitHubQueryClient.GhCliTokenVariable);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var changed = await _poller.SweepAsync(stoppingToken);
                if (changed > 0) _logger.LogInformation("GitHub sweep observed {Count} change(s)", changed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "GitHub sweep failed");
            }

            try { await Task.Delay(_interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
