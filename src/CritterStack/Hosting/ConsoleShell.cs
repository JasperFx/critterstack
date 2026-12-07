using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Bobcat.Ui.Hosting;

namespace CritterStack.Hosting;

/// <summary>
/// The run console's own pages (Bobcat.Ui's run board, a run, a specification, a runner) under critterstack's shell: one
/// origin, critterstack's navigation on top, critterstack's colours.
/// </summary>
/// <remarks>
/// <para>
/// critterstack's SPA owns the root and its own routes, the Event Model page included (it draws the canvas and carries the
/// halves and the tools' warnings). The console's pages are Bobcat's: rather than fork them again, this host serves the page
/// the Bobcat.Ui package embeds for <see cref="Pages"/>, through the package's public <c>UseBobcatUiSpa</c> in a branch, and
/// its asset files where critterstack's own build has none (<see cref="UseConsoleAssets"/>).
/// </para>
/// <para>
/// On the way out the console's <c>index.html</c> is reshaped (<see cref="Reshape"/>): Bobcat's dark class goes, the
/// stylesheet <see cref="ThemeStylesheet"/> from critterstack's own build maps Bobcat's colour tokens onto CritterWatch's
/// light palette and hides Bobcat's top bar, and critterstack's bar (<see cref="Bar"/>) stands in for it with plain links,
/// since the two SPAs are separate applications and a move between them is a page load. ⚠️ Bobcat.Ui offers no way to do
/// this (no path base, no route subset, no shell or theme hook), so the reshape leans on its page's markup and token names:
/// if they move, the console's pages fall back to Bobcat's own look and bar, never to a broken page.
/// </para>
/// </remarks>
public static partial class ConsoleShell
{
    /// <summary>The console's page routes, served from Bobcat.Ui's page. Everything else at the root is critterstack's.</summary>
    public static readonly string[] Pages = ["/runs", "/runners"];

    /// <summary>critterstack's stylesheet for the console's pages, from its own front end's <c>public/</c> folder.</summary>
    public const string ThemeStylesheet = "/console-shell.css";

    /// <summary>
    /// The script that fills in the bar's ⚑ count, "You" and About (critterstack#56): a second entry of critterstack's own front end,
    /// built under a fixed name, reading what the SPA's top bar reads with the SPA's own code.
    /// </summary>
    public const string ConsoleBarScript = "/console-bar.js";

    /// <summary>
    /// Light, Dark or System before first paint (critterstack#73): the SPA's <c>lib/theme.ts</c> <c>THEME_PREPAINT</c>, verbatim
    /// (<c>ConsoleShellTests</c> pins the two together). It puts Bobcat's <c>dark</c> class back when the person chose dark, so the
    /// console's pages follow the same choice as critterstack's, and <see cref="ThemeStylesheet"/>'s <c>html.dark</c> block maps its tokens.
    /// </summary>
    public const string ThemeScript =
        "(function(){try{var c=localStorage.getItem('critterstack.theme');var d=c==='dark'||(c!=='light'&&window.matchMedia('(prefers-color-scheme: dark)').matches);" +
        "var r=document.documentElement;if(d){r.classList.add('dark')}else{r.classList.remove('dark')}r.setAttribute('data-theme',c==='light'||c==='dark'?c:'system')}catch(e){}})()";

    /// <summary>A console page: <c>/runs</c>, a run, a specification, a runner.</summary>
    public static bool IsPage(PathString path) => Pages.Any(x => path.StartsWithSegments(x, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Serve the console's pages from Bobcat.Ui's embedded page, reshaped. Before critterstack's own SPA, whose fallback would
    /// otherwise answer every route with critterstack's page.
    /// </summary>
    public static IApplicationBuilder UseConsolePages(this IApplicationBuilder app)
        => app.MapWhen(context => HttpMethods.IsGet(context.Request.Method) && IsPage(context.Request.Path), branch =>
        {
            branch.Use(async (context, next) =>
            {
                var original = context.Response.Body;
                using var buffer = new MemoryStream();
                context.Response.Body = buffer;
                try
                {
                    await next(context);
                }
                finally
                {
                    context.Response.Body = original;
                }

                buffer.Position = 0;
                if (context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
                {
                    // A run's page links back to the agent session that started it (critterstack#17), when Bobcat stamped one.
                    var session = RunIdOf(context.Request.Path) is { } runId
                        ? context.RequestServices.GetService<global::Bobcat.Ui.Runs.MonitorRunRegistry>()?.Read(runId, run => run.Session)
                        : null;
                    // Named as the Agents page names it (critterstack#70), the id in the tip: the page beneath says "ran by" the same name.
                    var label = session is { Length: > 0 }
                        ? (await CritterStack.Coordination.Sessions.RunSessionLinks.DescribeAsync(session, context.RequestServices, context.RequestAborted))?.Label
                        : null;
                    var html = Encoding.UTF8.GetBytes(Reshape(Encoding.UTF8.GetString(buffer.ToArray()), context.Request.Path, session, label));
                    context.Response.ContentLength = html.Length;
                    await original.WriteAsync(html, context.RequestAborted);
                }
                else
                {
                    await buffer.CopyToAsync(original, context.RequestAborted);
                }
            });

            branch.UseBobcatUiSpa();
        });

    /// <summary>
    /// Serve the console page's own files (its scripts, styles and images) where critterstack's build has no file of the
    /// name. After critterstack's static files, before critterstack's index fallback. Names do not collide: Vite hashes
    /// every asset.
    /// </summary>
    public static IApplicationBuilder UseConsoleAssets(this IApplicationBuilder app)
        => app.UseWhen(context => HttpMethods.IsGet(context.Request.Method)
                                  && !context.Request.Path.StartsWithSegments("/api")
                                  && Path.HasExtension(context.Request.Path.Value),
            branch => branch.UseBobcatUiSpa());

    /// <summary>
    /// The console's <c>index.html</c> as critterstack serves it: light, critterstack's stylesheet last in the head, its icon
    /// and title, and critterstack's bar as the first thing in the body.
    /// </summary>
    public static string Reshape(string html, PathString path, string? session = null, string? sessionLabel = null)
    {
        html = DarkClass().Replace(html, "$1");
        html = BobcatIcon().Replace(html, """<link rel="icon" href="/jasperfx-avatar.png" type="image/png" />""");
        html = Title().Replace(html, "<title>critterstack · runs</title>");
        html = HeadEnd().Replace(html, $"""<link rel="stylesheet" href="{ThemeStylesheet}" /></head>""", 1);
        html = HeadStart().Replace(html, match => $"{match.Value}<script data-cs-theme>{ThemeScript}</script>", 1);
        return BodyStart().Replace(html, match => match.Value + Bar(path, session, sessionLabel), 1);
    }

    /// <summary>The run a console page is about: <c>/runs/{id}</c> and every page under it (a spec), else null.</summary>
    public static Guid? RunIdOf(PathString path)
        => path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) is ["runs", var id, ..] && Guid.TryParse(id, out var runId)
            ? runId
            : null;

    /// <summary>critterstack's top bar, as plain links: a move to critterstack's own pages loads critterstack's SPA. On a run's page
    /// started by an agent session, a link back to that session's page (critterstack#17).</summary>
    /// <param name="sessionLabel">The session as the Agents page names it (<see cref="CritterStack.Coordination.Sessions.RunSessionLinks"/>); null shows its short id.</param>
    public static string Bar(PathString path, string? session = null, string? sessionLabel = null)
    {
        var tabs = new (string Href, string Label)[]
        {
            ("/", "Ready"), ("/plans", "Plans"), ("/agents", "Agents"), ("/timeline", "Timeline"), ("/repositories", "Repositories"), ("/runs", "Runs"),
            ("/memories", "Memories"), ("/event-model", "Event Model"),
        };

        var links = string.Concat(tabs.Select(tab =>
        {
            var active = tab.Href == "/runs" && IsPage(path) ? " is-active" : "";
            // Memories shows once the store holds one (critterstack#57): drawn hidden, and /console-bar.js shows it.
            var hidden = tab.Href == "/memories" ? "data-cs-memories hidden " : "";
            return $"""<a {hidden}class="cs-shell-tab{active}" href="{tab.Href}">{WebUtility.HtmlEncode(tab.Label)}</a>""";
        }));

        var back = session is { Length: > 0 }
            ? $"""<a class="cs-shell-session" href="/agents/{Uri.EscapeDataString(session)}" data-tip="the agent session that started this run: {WebUtility.HtmlEncode(session)}" aria-label="the agent session that started this run: {WebUtility.HtmlEncode(session)}">↩ {WebUtility.HtmlEncode(sessionLabel is { Length: > 0 } ? sessionLabel : $"session {(session.Length > 8 ? session[..8] : session)}")}</a>"""
            : "";

        // The rest of App.vue's bar (critterstack#56): the ⚑ count, "You" and About. They are filled in by ConsoleBarScript, built from the
        // SPA's own code; without it they stay as drawn here: a link to what waits on you, an empty name, a closed dialog.
        var alert = """<a class="cs-shell-alert" href="/?waiting=open" data-cs-alert data-tone="clear" data-tip="What waits on you" aria-label="What waits on you"><span class="cs-shell-alert-icon">⚑</span><span class="cs-shell-alert-count" data-cs-alert-count>·</span></a>""";
        var actor = """<label class="cs-shell-actor" title="Who your decisions, answers, notes and edits are recorded as. critterstack has no sign-in: this is kept in this browser.">You <input type="text" placeholder="your name" data-cs-actor /></label>""";
        // Light, Dark or System (critterstack#73): drawn as System, and /console-bar.js shows the stored choice and steps it.
        var theme = """<button type="button" class="cs-shell-theme" data-cs-theme-toggle data-tip="Theme: System" aria-label="Theme">◐</button>""";
        var about = """<button type="button" class="cs-shell-about" title="About critterstack" aria-label="About critterstack" data-cs-about>ⓘ</button><dialog class="cs-shell-about-dialog" data-cs-about-dialog><h3>About critterstack</h3><div data-cs-about-body></div><button type="button" data-cs-about-close>Close</button></dialog>""";

        return $"""<header class="cs-shell" data-critterstack-shell><a class="cs-shell-brand" href="/"><img src="/jasperfx-avatar.png" alt="" class="cs-shell-mark" /><span class="cs-shell-word">critterstack</span></a><nav class="cs-shell-tabs">{links}</nav>{back}{alert}{actor}<a class="cs-shell-docs" href="{AboutEndpoints.Docs}/guide/run-board" target="_blank" rel="noopener">Docs ↗</a>{theme}{about}<script type="module" src="{ConsoleBarScript}"></script></header>""";
    }

    [GeneratedRegex("""(<html\b[^>]*?)\s+class="dark"(?=[^>]*>)""", RegexOptions.IgnoreCase)]
    private static partial Regex DarkClass();

    [GeneratedRegex("""<link\s+rel="icon"[^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex BobcatIcon();

    [GeneratedRegex("""<title>[^<]*</title>""", RegexOptions.IgnoreCase)]
    private static partial Regex Title();

    [GeneratedRegex("""</head>""", RegexOptions.IgnoreCase)]
    private static partial Regex HeadEnd();

    [GeneratedRegex("""<head\b[^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex HeadStart();

    [GeneratedRegex("""<body\b[^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex BodyStart();
}
