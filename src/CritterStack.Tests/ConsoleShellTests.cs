using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Shouldly;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary>The run console's page as critterstack serves it: Bobcat's markup, critterstack's bar and colours.</summary>
public class ConsoleShellTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html lang="en" class="dark">
          <head>
            <meta charset="UTF-8" />
            <title>Bobcat</title>
            <link rel="icon" href="/favicon.png" type="image/png" />
            <script type="module" crossorigin src="/assets/index-rMnZTW6m.js"></script>
            <link rel="stylesheet" crossorigin href="/assets/index-BNhhdsHy.css">
          </head>
          <body>
            <div id="app"></div>
          </body>
        </html>
        """;

    [Fact]
    public void the_page_is_light_with_critterstacks_stylesheet_last_in_the_head()
    {
        var html = ConsoleShell.Reshape(Page, "/runs");

        html.ShouldContain("""<html lang="en">""");
        // Bobcat's dark class goes; the theme script puts it back only for a person who chose dark (critterstack#73).
        html.ShouldNotContain("class=\"dark\"");
        html.IndexOf(ConsoleShell.ThemeStylesheet, StringComparison.Ordinal)
            .ShouldBeGreaterThan(html.IndexOf("/assets/index-BNhhdsHy.css", StringComparison.Ordinal));
        html.ShouldContain("<title>critterstack · runs</title>");
        html.ShouldContain("""<link rel="icon" href="/jasperfx-avatar.png" type="image/png" />""");
    }

    [Fact]
    public void critterstacks_bar_opens_the_body_once_with_runs_active()
    {
        var html = ConsoleShell.Reshape(Page, "/runs/7f3a/specs/Orders%2Fa");

        html.IndexOf("data-critterstack-shell", StringComparison.Ordinal).ShouldBeLessThan(html.IndexOf("<div id=\"app\">", StringComparison.Ordinal));
        html.Split("data-critterstack-shell").Length.ShouldBe(2);
        html.ShouldContain("""<a class="cs-shell-tab is-active" href="/runs">Runs</a>""");
        html.ShouldContain("""<a class="cs-shell-tab" href="/event-model">Event Model</a>""");
    }

    [Theory]
    [InlineData("/runs", true)]
    [InlineData("/runs/7f3a", true)]
    [InlineData("/RUNS/7f3a", true)]
    [InlineData("/runners/box-1", true)]
    [InlineData("/runsheet", false)]
    [InlineData("/event-model", false)]
    [InlineData("/api/runs", false)]
    [InlineData("/", false)]
    public void only_the_consoles_routes_are_its_pages(string path, bool page)
        => ConsoleShell.IsPage(new PathString(path)).ShouldBe(page);

    [Fact]
    public void a_page_whose_markup_moved_is_served_as_it_is_rather_than_broken()
    {
        const string bare = "<p>no head, no body</p>";

        ConsoleShell.Reshape(bare, "/runs").ShouldBe(bare);
    }

    [Fact]
    public void a_runs_page_links_back_to_the_agent_session_that_started_it()
    {
        // critterstack#17: Bobcat stamps the session on the run; the console's own page says nothing of critterstack's agents.
        var html = ConsoleShell.Reshape(Page, "/runs/7f3a", "sess-1234567890");

        html.ShouldContain("""<a class="cs-shell-session" href="/agents/sess-1234567890" data-tip="the agent session that started this run: sess-1234567890" aria-label="the agent session that started this run: sess-1234567890">↩ session sess-123</a>""");

        // Named as the Agents page names it, the id in the tip (critterstack#70).
        ConsoleShell.Reshape(Page, "/runs/7f3a", "sess-1234567890", "CritterWatch Work")
            .ShouldContain("""aria-label="the agent session that started this run: sess-1234567890">↩ CritterWatch Work</a>""");
        ConsoleShell.Reshape(Page, "/runs").ShouldNotContain("cs-shell-session");
        html.ShouldContain("""<a class="cs-shell-tab" href="/agents">Agents</a>""");
    }

    [Fact]
    public void the_bar_carries_the_spas_tabs_its_waiting_count_you_and_about()
    {
        // critterstack#56: moving between Runs and the rest must not look like leaving the app.
        var html = ConsoleShell.Bar("/runs");

        var spa = File.ReadAllText(Path.Combine(repositoryRoot(), "src", "CritterStack.FrontEnd", "src", "App.vue"));
        var spaTabs = Regex.Matches(spa, """class="bm-tab"[^>]*>([^<]+)</""").Select(m => m.Groups[1].Value).ToArray();
        var barTabs = Regex.Matches(html, """class="cs-shell-tab[^"]*" href="[^"]*">([^<]+)</a>""").Select(m => m.Groups[1].Value).ToArray();
        spaTabs.ShouldNotBeEmpty();
        barTabs.ShouldBe(spaTabs);

        html.ShouldContain("""href="/?waiting=open" data-cs-alert""");
        html.ShouldContain("data-cs-alert-count");
        html.ShouldContain("data-cs-actor");
        html.ShouldContain("data-cs-about");
        html.ShouldContain("""<a data-cs-memories hidden class="cs-shell-tab" href="/memories">Memories</a>""");
        html.ShouldContain($"""<script type="module" src="{ConsoleShell.ConsoleBarScript}"></script>""");
    }

    private static string repositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "critterstack.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("no critterstack.slnx above the test assembly");
    }

    [Fact]
    public void the_run_a_console_page_is_about_is_read_off_its_path()
    {
        var id = Guid.NewGuid();
        ConsoleShell.RunIdOf($"/runs/{id}").ShouldBe(id);
        ConsoleShell.RunIdOf($"/runs/{id}/specs/Orders%2Fa").ShouldBe(id);
        ConsoleShell.RunIdOf("/runs").ShouldBeNull();
        ConsoleShell.RunIdOf("/runners/abc").ShouldBeNull();
        ConsoleShell.RunIdOf("/runs/not-a-run").ShouldBeNull();
    }

    [Fact]
    public void the_memories_tab_drawn_hidden_is_not_displayed_while_the_store_holds_no_memory()
    {
        // critterstack#70: `.cs-shell-tab { display: flex }` overrode the `hidden` attribute, so the tab showed with no memories.
        ConsoleShell.Bar("/runs").ShouldContain("""<a data-cs-memories hidden class="cs-shell-tab" href="/memories">Memories</a>""");

        var css = File.ReadAllText(Path.Combine(repositoryRoot(), "src", "CritterStack.FrontEnd", "public", "console-shell.css"));
        System.Text.RegularExpressions.Regex.IsMatch(css, @"\.cs-shell-tab\[hidden\]\s*\{[^}]*display:\s*none").ShouldBeTrue();
    }

    [Fact]
    public void the_bars_indicators_carry_a_tip_and_no_native_title()
    {
        // critterstack#68: the ⚑ count and the session link say what they mean on data-tip, which console-shell.css shows on hover and focus.
        var bar = ConsoleShell.Bar("/runs/7f3a", "sess-1234567890", "CritterWatch Work");
        bar.ShouldContain("data-cs-alert data-tone=\"clear\" data-tip=\"What waits on you\"");
        bar.ShouldContain("""class="cs-shell-session" href="/agents/sess-1234567890" data-tip=""");
        var css = File.ReadAllText(Path.Combine(repositoryRoot(), "src", "CritterStack.FrontEnd", "public", "console-shell.css"));
        css.ShouldContain(".cs-shell [data-tip]:hover::after");
    }

    [Fact]
    public void the_console_follows_the_persons_theme_before_first_paint()
    {
        // critterstack#73: the stored Light / Dark / System choice is applied first thing in the head, before Bobcat's stylesheet paints.
        var html = ConsoleShell.Reshape(Page, "/runs");
        var script = html.IndexOf($"<script data-cs-theme>{ConsoleShell.ThemeScript}</script>", StringComparison.Ordinal);

        script.ShouldBeGreaterThan(html.IndexOf("<head>", StringComparison.Ordinal));
        script.ShouldBeLessThan(html.IndexOf("/assets/index-BNhhdsHy.css", StringComparison.Ordinal));
        ConsoleShell.ThemeScript.ShouldContain("critterstack.theme");

        // The same script critterstack's own page runs, so the two halves of the site never disagree.
        var index = File.ReadAllText(Path.Combine(repositoryRoot(), "src", "CritterStack.FrontEnd", "index.html"));
        index.ShouldContain($"<script data-cs-theme>{ConsoleShell.ThemeScript}</script>");
    }

    [Fact]
    public void the_bar_carries_the_theme_control_beside_about()
    {
        var bar = ConsoleShell.Bar("/runs");
        bar.IndexOf("data-cs-theme-toggle", StringComparison.Ordinal).ShouldBeLessThan(bar.IndexOf("data-cs-about", StringComparison.Ordinal));
        var css = File.ReadAllText(Path.Combine(repositoryRoot(), "src", "CritterStack.FrontEnd", "public", "console-shell.css"));
        css.ShouldContain("html.dark {");
    }
}
