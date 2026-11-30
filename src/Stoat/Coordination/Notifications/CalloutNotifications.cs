using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stoat.Coordination.PlanRunners;

namespace Stoat.Coordination.Notifications;

/// <summary>The kinds of notification a person can choose in <c>Stoat:Notifications:Kinds</c> (stoat#222), and which runner callout each covers.</summary>
public static class NotificationKinds
{
    public const string Question = "question";
    public const string GiveUp = "give-up";

    /// <summary>A manual-review PR waiting for its review, or a PR the runner's agent could not fix or merge (a <c>fix</c> or <c>merge</c> callout).</summary>
    public const string Review = "review";

    /// <summary>A node a person does came ready: turn CI back on, publish, judge a stress run.</summary>
    public const string Person = "person";

    /// <summary>A plan with work waiting and nothing running (<see cref="Plans.PlanNeedsView.Stalled"/>).</summary>
    public const string Stalled = "stalled";

    /// <summary>A runner held by a usage limit or one of its own limits.</summary>
    public const string Limit = "limit";

    public const string MainRed = "main-red";
    public const string Drift = "drift";
    public const string GoAhead = "go-ahead";
    public const string Cloud = "cloud";

    /// <summary>What notifies unless <c>Kinds</c> says otherwise: everything that waits on a person, never the go-aheads a plan of fifty issues would flood.</summary>
    public static readonly IReadOnlySet<string> Default = new HashSet<string> { Question, GiveUp, Review, Person, Stalled, Limit, MainRed, Drift };

    /// <summary>The kind a runner callout notifies as; null for one with no kind of its own, which notifies under its own name.</summary>
    public static string? OfCallout(string callout) => callout switch
    {
        "question" => Question,
        "give-up" => GiveUp,
        "fix" or "merge" => Review,
        "main-red" => MainRed,
        "drift" => Drift,
        "usage-limit" or "limit" => Limit,
        "go-ahead" => GoAhead,
        "cloud" => Cloud,
        _ => null,
    };


    /// <summary>Which comes first when there are too many at once: what an agent is stopped on, then what holds a run, then the rest.</summary>
    public static int Urgency(string kind) => kind switch
    {
        Question => 0,
        GiveUp => 1,
        Stalled => 2,
        MainRed => 3,
        Person => 4,
        Review => 5,
        _ => 6,
    };
}

/// <summary>
/// Where callout notifications go (stoat#116, #222), from <c>Stoat:Notifications</c>. Nothing leaves the box unless configured:
/// a webhook and Discord are always opt-in. On macOS the desktop is ON when nothing is configured (stoat#141), since an agent
/// waiting on a person nobody told is the failure this exists for; it stays on the machine, and <c>Desktop: false</c> turns it off.
/// </summary>
/// <param name="Desktop">An OS notification on this box: <c>terminal-notifier</c> on macOS when installed (a click opens the node), else
/// <c>osascript</c>, which macOS credits to Script Editor; <c>notify-send</c> on Linux.</param>
/// <param name="Webhook">A URL to POST each notification to: ntfy, a Slack incoming webhook, anything that takes a POST.</param>
/// <param name="WebhookFormat"><c>json</c> (the default: a <c>text</c> field Slack reads, and the fields) or <c>text</c> (the
/// sentence alone, the body ntfy shows as it is).</param>
/// <param name="Kinds">The kinds that notify (<see cref="NotificationKinds"/>); <see cref="NotificationKinds.Default"/> unless configured.</param>
/// <param name="BaseUrl">Where the plan page is, for the link: coordination's address (5526) unless configured.</param>
/// <param name="Discord">A Discord channel's webhook URL (<c>Stoat:Notifications:Discord:Webhook</c>), posted an embed per notification
/// (stoat#222). A secret: configuration only, never a plan.</param>
public record NotificationSettings(bool Desktop, string? Webhook, string WebhookFormat, IReadOnlySet<string> Kinds, string BaseUrl, string? Discord = null)
{
    public static IReadOnlySet<string> DefaultKinds => NotificationKinds.Default;

    public bool Enabled => Desktop || Webhook is not null || Discord is not null;

    /// <summary>The most notifications one pass sends before the rest are summed up in one (stoat#222): a restart with forty
    /// PRs open must not be forty notifications.</summary>
    public const int MaxAtOnce = 5;

    /// <param name="macOS">Is this box a Mac (stoat#141)? Defaults to asking the OS; a test says.</param>
    public static NotificationSettings From(IConfiguration configuration, bool? macOS = null)
    {
        var section = configuration.GetSection("Stoat:Notifications");
        var named = section.GetSection("Kinds").Get<string[]>() is { Length: > 0 } listed ? listed : null;

        // Nothing said about the desktop on a Mac: on.
        var desktopUnsaid = string.IsNullOrWhiteSpace(section["Desktop"]);
        var macDefault = desktopUnsaid && (macOS ?? OperatingSystem.IsMacOS());
        var kinds = named is not null ? named.Select(x => x.Trim()).ToHashSet(StringComparer.Ordinal) : NotificationKinds.Default;
        return new NotificationSettings(
            macDefault || section.GetValue<bool>("Desktop"),
            string.IsNullOrWhiteSpace(section["Webhook"]) ? null : section["Webhook"]!.Trim(),
            section["WebhookFormat"]?.Trim().ToLowerInvariant() == "text" ? "text" : "json",
            kinds,
            (section["BaseUrl"] ?? Stoat.Hosting.StoatHostUrls.Coordination).TrimEnd('/'),
            string.IsNullOrWhiteSpace(section["Discord:Webhook"]) ? null : section["Discord:Webhook"]!.Trim());
    }

    /// <summary>The node's page when there is a node, the plan's otherwise: where a click lands.</summary>
    public string LinkFor(string plan, string? node)
        => $"{BaseUrl}/plans/{Uri.EscapeDataString(plan)}{(node is null ? "" : $"/nodes/{Uri.EscapeDataString(node)}")}";
}

/// <summary>One thing worth a person's attention, as it is sent.</summary>
/// <param name="Key">What makes it "the same one" across passes, and the desktop's group, so a repeat replaces rather than stacks.</param>
/// <param name="Heading">The node's title, when there is one.</param>
public record CalloutNotification(string Plan, string? Node, string Kind, string Detail, string Link, string? Resume,
    string? Key = null, string? Heading = null, string? Repository = null, string? Color = null)
{
    /// <summary>"Stoat: outbox/pass-safety — question".</summary>
    public string Title => $"Stoat: {Plan}{(Node is null ? "" : $"/{Node}")} — {Kind}";

    public string Sentence => $"{Title}: {Detail}{(Resume is null ? "" : $"\nResume it: {Resume}")}\n{Link}";
}

/// <summary>
/// Which notifications are due (stoat#116, #222), as a pure function of what was already notified, what the connected runners
/// say now, the questions waiting on a person and the plans' statuses.
/// </summary>
/// <remarks>
/// A runner recomputes its callouts every poll and stamps each with the poll's time, so "the same callout" is its plan,
/// node and kind: it notifies when it first appears, and again only after it has gone away (the cause was fixed) and come
/// back. ⚠️ A runner that is not connected never notifies (<c>a_disconnected_runners_callouts_never_notify</c>): its
/// callouts are history, the same rule the plan page and the strip keep (stoat#112).
/// <para>
/// A worker's <c>ask_person</c> question notifies too, once it waits on a person (stoat#120): marked for a person, handed on
/// by the lead, or marked for an agent on a plan whose lead is gone. It needs no runner, and rides the <c>question</c> kind;
/// "the same question" is its id.
/// </para>
/// <para>
/// What a plan's status says waits on a person notifies by the same rule (stoat#222): a manual-review PR (per PR), a person's node
/// that came ready, a stalled plan. Read from <see cref="NodeStatusView.Needs"/> and <see cref="Plans.PlanNeedsView"/>, so a
/// notification can never disagree with the card or the plan's needs panel.
/// </para>
/// </remarks>
public static class CalloutNotifier
{
    public static (IReadOnlyList<CalloutNotification> Send, IReadOnlySet<string> Notified) Due(
        IReadOnlySet<string> notified, IEnumerable<PlanRunnerView> runners, NotificationSettings settings,
        IEnumerable<Leads.RoutedQuestion>? questions = null, IReadOnlyDictionary<string, PlanStatusView>? statuses = null)
    {
        var now = new HashSet<string>(StringComparer.Ordinal);
        var send = new List<CalloutNotification>();
        statuses ??= new Dictionary<string, PlanStatusView>();

        NodeStatusView? nodeOf(string plan, string? node)
            => node is null ? null : statuses.GetValueOrDefault(plan)?.Nodes.FirstOrDefault(x => x.Id == node);

        // A callout's own name still selects it (`fix`, `usage-limit`), as Kinds read before stoat#222.
        void add(string key, string plan, string? node, string kind, string detail, string? resume, string? named = null)
        {
            if (!(settings.Kinds.Contains(kind) || named is not null && settings.Kinds.Contains(named)) || !now.Add(key) || notified.Contains(key)) return;
            var view = nodeOf(plan, node);
            send.Add(new CalloutNotification(plan, node, kind, detail, settings.LinkFor(plan, node), resume, key,
                view?.Title, view?.Repository, statuses.GetValueOrDefault(plan)?.Color));
        }

        foreach (var runner in runners.Where(x => x.Connected))
        {
            foreach (var callout in runner.Callouts)
            {
                // A runner's review callout is the statuses' to say, per PR, below: saying it twice is one notification too many.
                if (callout.Kind == "review") continue;
                var kind = NotificationKinds.OfCallout(callout.Kind) ?? callout.Kind;
                add($"{runner.Plan}/{callout.Node}/{callout.Kind}", runner.Plan, callout.Node, kind, callout.Detail, callout.Resume?.Command, callout.Kind);
            }
        }

        foreach (var asked in (questions ?? []).Where(x => x.Route == Leads.QuestionRoutes.Person))
        {
            var handedOn = asked.Question.EscalatedBy is { } lead
                ? $" (handed on by {lead}{(asked.Question.EscalationReason is { } why ? $": {why}" : "")})"
                : "";
            add($"{asked.Plan}/{asked.Node}/ask/{asked.Question.Id}", asked.Plan, asked.Node, NotificationKinds.Question,
                $"{asked.Question.Agent} asks: {asked.Question.Text}{handedOn}", null);
        }

        foreach (var (slug, status) in statuses)
        {
            if (status.Needs is { Stalled: true } needs) add($"{slug}//stalled", slug, null, NotificationKinds.Stalled, needs.Headline, null);

            foreach (var node in status.Nodes.Where(x => x.Status != "done"))
            {
                if (node.Needs.Contains(Plans.NodeNeeds.Person))
                    add($"{slug}/{node.Id}/person", slug, node.Id, NotificationKinds.Person, $"{node.Title} is ready for you", null);

                if (!node.Needs.Contains(Plans.NodeNeeds.Merge)) continue;
                foreach (var pr in (node.Prs ?? []).Where(x => x.IsOpen))
                {
                    var ci = node.CiOff is not null && pr.Checks is null ? ", CI off" : "";
                    add($"{slug}/{node.Id}/review/{pr.Number}", slug, node.Id, NotificationKinds.Review,
                        $"PR #{pr.Number} waits for your review{ci}: {node.Title}", null);
                }
            }
        }

        return (send, now);
    }

    /// <summary>
    /// At most <paramref name="max"/> at once (stoat#222): the most urgent first, and the rest summed up in one that links to Stoat,
    /// so a restart with forty open PRs is a handful of notifications, not forty.
    /// </summary>
    public static IReadOnlyList<CalloutNotification> Batch(IReadOnlyList<CalloutNotification> send, NotificationSettings settings, int max = NotificationSettings.MaxAtOnce)
    {
        if (send.Count <= max) return send;

        var ordered = send.OrderBy(x => NotificationKinds.Urgency(x.Kind)).ToList();
        var shown = ordered.Take(max - 1).ToList();
        var rest = ordered.Skip(max - 1).ToList();
        var counts = string.Join(", ", rest.GroupBy(x => x.Kind).OrderBy(g => NotificationKinds.Urgency(g.Key)).Select(g => $"{g.Count()} {g.Key}"));
        shown.Add(new CalloutNotification("stoat", null, "summary", $"{rest.Count} more wait on you: {counts}", settings.BaseUrl, null, "summary"));
        return shown;
    }
}

/// <summary>The Discord channel (stoat#222): one embed per notification. Pure, so the payload is tested without Discord.</summary>
public static class DiscordNotification
{
    public static object Payload(CalloutNotification notification)
    {
        var fields = new List<object> { new { name = "Plan", value = notification.Plan, inline = true } };
        if (notification.Node is { } node) fields.Add(new { name = "Node", value = node, inline = true });
        if (notification.Repository is { } repository) fields.Add(new { name = "Repository", value = repository, inline = true });

        return new
        {
            username = "Stoat",
            // Nothing in an agent's words may ping a channel: no @everyone, no roles, no users.
            allowed_mentions = new { parse = Array.Empty<string>() },
            embeds = new[]
            {
                new
                {
                    title = clip($"{notification.Kind}: {notification.Heading ?? notification.Node ?? notification.Plan}", 256),
                    description = clip(notification.Detail, 4000),
                    url = notification.Link,
                    color = Color(notification.Color),
                    fields,
                    footer = notification.Resume is { } resume ? new { text = clip($"Resume it: {resume}", 2000) } : null
                }
            }
        };
    }

    /// <summary>A plan's <c>#rrggbb</c> as Discord's integer, or Stoat's neutral when it has none.</summary>
    public static int Color(string? hex)
        => hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex[1..], System.Globalization.NumberStyles.HexNumber, null, out var value) ? value : 0x64748b;

    /// <summary>How long Discord says to wait after a 429, capped: it is honoured, never retried tight, and never waited on for long.</summary>
    public static TimeSpan RetryAfter(string body)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("retry_after", out var after) && after.TryGetDouble(out var seconds))
                return TimeSpan.FromSeconds(Math.Clamp(seconds, 0.5, 30));
        }
        catch (System.Text.Json.JsonException)
        {
        }

        return TimeSpan.FromSeconds(5);
    }

    private static string clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary>
/// macOS's notifier (stoat#222): <c>terminal-notifier</c> when it is installed, which posts as itself with a title, a click that opens the node and
/// a group a repeat replaces; else <c>osascript</c>, which macOS credits to Script Editor.
/// </summary>
public static class TerminalNotifier
{
    public const string Name = "terminal-notifier";

    public const string Install = "brew install terminal-notifier";

    /// <summary>Where it is on PATH, or in Homebrew's two homes (a server started by launchd has a thin PATH); null when it is not installed.</summary>
    public static string? Find(string? path = null, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var dirs = (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/opt/homebrew/bin", "/usr/local/bin"]);
        return dirs.Select(x => Path.Combine(x, Name)).FirstOrDefault(exists);
    }

    public static IReadOnlyList<string> Arguments(CalloutNotification notification, string body)
        =>
        [
            "-title", "Stoat",
            "-subtitle", $"{notification.Kind} · {notification.Plan}{(notification.Node is null ? "" : $"/{notification.Node}")}",
            "-message", body,
            "-open", notification.Link,
            "-group", notification.Key ?? notification.Title
        ];
}

/// <summary>
/// Sends what <see cref="CalloutNotifier"/> says is due (stoat#116), checking the in-memory runner registry every few
/// seconds. Registered always, and idle unless <c>Stoat:Notifications</c> names a channel. A channel that fails is logged
/// and never retried for that callout: a notification is a nudge, not a delivery guarantee.
/// </summary>
public sealed class CalloutNotificationService(
    PlanRunnerRegistry runners, Plans.IPlanReader plans, Observations.IObservationReader observations, Live.CoordinationChangeSignal signal,
    IConfiguration configuration, IHttpClientFactory http, ILogger<CalloutNotificationService> logger)
    : BackgroundService
{
    private static readonly TimeSpan every = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = NotificationSettings.From(configuration);
        if (!settings.Enabled) return;

        _notifier = OperatingSystem.IsMacOS() ? TerminalNotifier.Find() : null;
        logger.LogInformation("Callout notifications on: {Channels} for {Kinds}",
            string.Join(" + ", new[]
            {
                settings.Desktop ? (_notifier is null ? "desktop" : "desktop (terminal-notifier)") : null,
                settings.Webhook is null ? null : "webhook",
                settings.Discord is null ? null : "discord"
            }.Where(x => x is not null)),
            string.Join(", ", settings.Kinds.Order()));

        IReadOnlySet<string> notified = new HashSet<string>();
        IReadOnlyList<Leads.RoutedQuestion> questions = [];
        IReadOnlyDictionary<string, PlanStatusView> statuses = new Dictionary<string, PlanStatusView>();
        long? read = null;
        using var timer = new PeriodicTimer(every);
        do
        {
            // The store is re-read only when it moved: an answer, an escalation, a lead coming or going, a PR swept, a node done,
            // and a session the probe saw change (its lead dying) all pulse the signal.
            if (read != signal.Version)
            {
                read = signal.Version;
                (questions, statuses) = await readAsync(stoppingToken);
            }

            var (send, now) = CalloutNotifier.Due(notified, runners.All(), settings, questions, statuses);
            notified = now;
            foreach (var notification in CalloutNotifier.Batch(send, settings)) await deliverAsync(settings, notification, stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private string? _notifier;

    private async Task<(IReadOnlyList<Leads.RoutedQuestion>, IReadOnlyDictionary<string, PlanStatusView>)> readAsync(CancellationToken ct)
    {
        try
        {
            var registry = await plans.LoadAsync(ct);
            var stores = await observations.LoadAsync(ct);
            return (Leads.QuestionRouting.Open(registry, stores, DateTimeOffset.UtcNow), PlanStatus.ForAll(registry, stores));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Could not read the plans for notifications: {Message}", e.Message);
            return ([], new Dictionary<string, PlanStatusView>());
        }
    }

    private async Task deliverAsync(NotificationSettings settings, CalloutNotification notification, CancellationToken ct)
    {
        if (settings.Desktop) desktop(notification);
        if (settings.Discord is { } discord) await discordAsync(discord, notification, ct);
        if (settings.Webhook is not { } url) return;

        try
        {
            using var client = http.CreateClient("stoat-notifications");
            using var response = settings.WebhookFormat == "text"
                ? await client.PostAsync(url, new StringContent(notification.Sentence, Encoding.UTF8, "text/plain"), ct)
                : await client.PostAsJsonAsync(url, new
                {
                    text = notification.Sentence,
                    plan = notification.Plan,
                    node = notification.Node,
                    kind = notification.Kind,
                    detail = notification.Detail,
                    link = notification.Link,
                    resume = notification.Resume
                }, ct);
            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Notification webhook answered {Status} for {Title}", (int)response.StatusCode, notification.Title);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Notification webhook unreachable for {Title}: {Message}", notification.Title, e.Message);
        }
    }

    private async Task discordAsync(string url, CalloutNotification notification, CancellationToken ct)
    {
        try
        {
            using var client = http.CreateClient("stoat-notifications");
            var payload = DiscordNotification.Payload(notification);
            using var response = await client.PostAsJsonAsync(url, payload, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                // Honoured once, never retried tight: a notification is a nudge, not a delivery guarantee.
                await Task.Delay(DiscordNotification.RetryAfter(await response.Content.ReadAsStringAsync(ct)), ct);
                using var again = await client.PostAsJsonAsync(url, payload, ct);
                if (!again.IsSuccessStatusCode) logger.LogWarning("Discord answered {Status} for {Title}", (int)again.StatusCode, notification.Title);
            }
            else if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Discord answered {Status} for {Title}", (int)response.StatusCode, notification.Title);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Discord unreachable for {Title}: {Message}", notification.Title, e.Message);
        }
    }

    private void desktop(CalloutNotification notification)
    {
        var body = notification.Detail.Length <= 200 ? notification.Detail : notification.Detail[..199] + "…";
        var start = OperatingSystem.IsMacOS()
            ? _notifier is { } notifier
                ? new ProcessStartInfo(notifier, TerminalNotifier.Arguments(notification, body))
                : new ProcessStartInfo("osascript", ["-e", $"display notification {appleScript(body)} with title {appleScript(notification.Title)}"])
            : OperatingSystem.IsLinux() ? new ProcessStartInfo("notify-send", [notification.Title, body]) : null;
        if (start is null)
        {
            logger.LogInformation("{Title}: {Detail}", notification.Title, body);
            return;
        }

        try
        {
            start.UseShellExecute = false;
            using var process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            logger.LogWarning("Desktop notification failed for {Title}: {Message}", notification.Title, e.Message);
        }
    }

    /// <summary>A string as an AppleScript literal: double-quoted, with backslashes and quotes escaped.</summary>
    private static string appleScript(string text) => $"\"{text.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
}
