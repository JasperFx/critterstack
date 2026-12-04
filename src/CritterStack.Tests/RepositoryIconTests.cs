using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;

namespace CritterStack.Tests;

public class RepositoryIconTests
{
    private static TreeFile file(string path, string sha = "aaaa", long size = 1000) => new(path, sha, size);

    [Fact]
    public void the_docs_sites_favicon_is_the_repositorys_icon()
    {
        RepositoryIcons.Pick([file("src/Web/wwwroot/favicon.ico", "b"), file("docs/public/favicon.ico", "c"), file("README.md")])!
            .Path.ShouldBe("docs/public/favicon.ico");
    }

    [Fact]
    public void an_svg_or_png_favicon_counts_and_ico_wins_beside_them()
    {
        RepositoryIcons.Pick([file("docs/public/favicon.svg")])!.Path.ShouldBe("docs/public/favicon.svg");
        RepositoryIcons.Pick([file("public/favicon.png"), file("public/favicon.ico")])!.Path.ShouldBe("public/favicon.ico");
        RepositoryIcons.Pick([file("docs/public/logo.svg")]).ShouldBeNull();
    }

    [Fact]
    public void a_sample_or_scratch_or_old_front_ends_icon_is_never_the_repositorys()
    {
        RepositoryIcons.Pick([
            file("src/Samples/WolverineChat/wwwroot/favicon.ico", "x"),
            file("scratch/BffTrialSolution/wwwroot/favicon.ico", "y"),
            file("src/FrontEnd_Old/public/favicon.ico", "z"),
            file("src/node_modules/thing/favicon.ico", "w"),
            file("src/Marten.Tests/wwwroot/favicon.ico", "v"),
        ]).ShouldBeNull();
    }

    [Fact]
    public void a_template_icon_is_never_the_repositorys_icon()
    {
        // ASP.NET Core's template favicon, carried byte for byte by JasperFx's WebServiceTarget.
        RepositoryIcons.Pick([file("src/WebServiceTarget/wwwroot/favicon.ico", "63e859b476eff5055e0e557aaa151ca8223fbeef")]).ShouldBeNull();
    }

    [Fact]
    public void a_splash_sized_image_is_never_served_as_an_icon()
    {
        RepositoryIcons.Pick([file("public/favicon.png", size: RepositoryIcons.MaxBytes + 1)]).ShouldBeNull();
    }

    [Fact]
    public void reads_a_tree_and_a_blob_as_github_answers_them()
    {
        var tree = RepositoryIcons.TreeFiles("""
            {"sha":"t","tree":[
              {"path":"docs","type":"tree","sha":"d"},
              {"path":"docs/public/favicon.ico","type":"blob","sha":"f1","size":1150}
            ],"truncated":false}
            """);
        tree.ShouldBe([new TreeFile("docs/public/favicon.ico", "f1", 1150)]);

        RepositoryIcons.BlobBytes("""{"content":"AAEC\nAw==\n","encoding":"base64"}""").ShouldBe(new byte[] { 0, 1, 2, 3 });
        RepositoryIcons.BlobBytes("""{"content":"x","encoding":"utf-8"}""").ShouldBeNull();
    }

    [Fact]
    public void the_store_keeps_what_it_found_across_a_restart_and_says_when_to_look_again()
    {
        var folder = Path.Combine(Path.GetTempPath(), "critterstack-icons", Guid.NewGuid().ToString("N"));
        var now = DateTimeOffset.UtcNow;
        var store = new RepositoryIconStore(folder);
        store.Due("JasperFx/marten", now, TimeSpan.FromDays(1)).ShouldBeTrue();

        store.Found("JasperFx/marten", new TreeFile("docs/public/favicon.ico", "364d4ca332d88b08eb141c4e9f66397d2ae7dac2", 4), [1, 2, 3, 4], now);
        store.None("JasperFx/weasel", now);

        var restarted = new RepositoryIconStore(folder);
        restarted.Due("jasperfx/MARTEN", now.AddHours(1), TimeSpan.FromDays(1)).ShouldBeFalse();
        restarted.Due("JasperFx/weasel", now.AddDays(2), TimeSpan.FromDays(1)).ShouldBeTrue();
        restarted.Manifest().ShouldBe(new Dictionary<string, string> { ["JasperFx/marten"] = "/api/repositories/JasperFx/marten/icon?v=364d4ca332d8" });
        restarted.Read("JasperFx/marten")!.Value.Bytes.ShouldBe(new byte[] { 1, 2, 3, 4 });
        restarted.Read("JasperFx/marten")!.Value.ContentType.ShouldBe("image/x-icon");
        restarted.Read("JasperFx/weasel").ShouldBeNull();
    }

    [Fact]
    public async Task the_sweep_downloads_an_icon_once_and_never_again_while_its_sha_stands()
    {
        var folder = Path.Combine(Path.GetTempPath(), "critterstack-icons", Guid.NewGuid().ToString("N"));
        var store = new RepositoryIconStore(folder);
        var github = new FakeGitHub();
        var plan = PlanParser.Parse("""
            schema: 1
            plan: icons
            title: Icons
            nodes:
              - id: a
                kind: issue
                repo: JasperFx/marten
                issue: 1
              - id: b
                kind: issue
                repo: JasperFx/weasel
                issue: 2
            """).Document!;
        var services = new ServiceCollection()
            .AddSingleton<IPlanReader>(new FixedPlanReader(new PlanRegistry([new RegisteredPlan("icons", PlanSource.Store, plan, null, DateTimeOffset.UtcNow, [])])))
            .AddSingleton<IRepositoryReader>(new FixedRepositoryReader(new RepositoryRegistry([])))
            .BuildServiceProvider();
        var sweep = new RepositoryIconService(services, store,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CritterStack:RepositoryIconRefreshHours"] = "0" }).Build(),
            NullLogger<RepositoryIconService>.Instance);

        (await sweep.SweepAsync(github, CancellationToken.None)).ShouldBe(1);
        (await sweep.SweepAsync(github, CancellationToken.None)).ShouldBe(1);

        github.Asked.Count(x => x.Contains("/git/blobs/")).ShouldBe(1);
        store.Manifest().Keys.ShouldBe(["JasperFx/marten"]);
        store.Read("JasperFx/marten")!.Value.Bytes.ShouldBe(new byte[] { 9, 9 });
    }

    private sealed class FakeGitHub : IGitHubQueryClient
    {
        public List<string> Asked { get; } = [];

        public Task<string> PostQueryAsync(string query, CancellationToken ct) => throw new NotSupportedException();

        public Task<string?> GetTextAsync(string path, CancellationToken ct)
        {
            Asked.Add(path);
            return Task.FromResult<string?>(path switch
            {
                "repos/JasperFx/marten/git/trees/HEAD?recursive=1" => """{"tree":[{"path":"docs/public/favicon.ico","type":"blob","sha":"f1","size":2}]}""",
                "repos/JasperFx/marten/git/blobs/f1" => """{"content":"CQk=","encoding":"base64"}""",
                "repos/JasperFx/weasel/git/trees/HEAD?recursive=1" => """{"tree":[{"path":"README.md","type":"blob","sha":"r","size":2}]}""",
                _ => null,
            });
        }
    }
}
