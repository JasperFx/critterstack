using Microsoft.AspNetCore.Http;
using Shouldly;
using Stoat.Hosting;

namespace Stoat.Tests;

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
        html.ShouldNotContain("dark");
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
}
