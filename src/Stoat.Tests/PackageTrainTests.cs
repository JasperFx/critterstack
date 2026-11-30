using System.Diagnostics;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.NuGet;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Runner;
using Stoat.Hosting.Setup;

namespace Stoat.Tests;

/// <summary>The local package train (stoat#217-#220): pack, promote, observe locally, replay.</summary>
public class PackageTrainTests
{
    // A rehearsal of JasperFx 3.0.0 on the local feed, a consumer in Marten on the 10.0 branch, and the real publish on nuget.org.
    private const string Train =
        """
        schema: 1
        plan: train
        repos:
          jasperfx:
            repo: JasperFx/jasperfx
            branch: '3.0'
          marten:
            repo: JasperFx/marten
            branch: '10.0'
        nodes:
          - id: rel-jasperfx
            kind: publish
            package: JasperFx
            version: 3.0.0
          - id: jfx-pack
            kind: publish
            package: JasperFx
            feed: local
            repo: jasperfx
            rehearses: rel-jasperfx
          - id: marten-takes-jasperfx
            kind: consume
            repo: marten
            package: JasperFx
            depends_on: [jfx-pack]
        """;

    private static RegisteredPlan plan(string yaml)
    {
        var result = PlanParser.Parse(yaml);
        result.Errors.ShouldBeEmpty();
        return new RegisteredPlan("train", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);
    }

    private static ObservationStores stores(string[] local, string[] real, string? pinned, RepositoryPack? recipe = null)
    {
        var nuGet = new NuGetStatusCache();
        nuGet.Upsert(new NuGetObservation("local", "JasperFx", local, null, DateTimeOffset.UtcNow));
        nuGet.Upsert(new NuGetObservation("nuget.org", "JasperFx", real, null, DateTimeOffset.UtcNow));

        var pins = new PackagePinCache();
        pins.Upsert(new PackagePin("JasperFx/marten", "JasperFx", pinned, "Directory.Packages.props", DateTimeOffset.UtcNow, "10.0"));

        var record = new RepositoryRecord { Id = "repo/JasperFx/jasperfx", Slug = "JasperFx/jasperfx", Pack = recipe };
        return ObservationStores.Empty() with
        {
            NuGet = nuGet,
            Pins = pins,
            Repositories = new RepositoryRegistry([record]),
            FolderFeeds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["local"] = "/feeds/local" }
        };
    }

    private static NodeStatusView node(PlanStatusView view, string id) => view.Nodes.Single(x => x.Id == id);

    // ---- versions --------------------------------------------------------------------------------------------------------

    [Fact]
    public void the_next_local_pack_is_one_past_the_highest_counter_of_that_release()
    {
        var onFeed = new[] { "3.0.0-local.1", "3.0.0-local.9", "3.0.0-local.10", "2.99.0-local.40", "3.0.0-pt209.3" }.Select(x => PackageVersion.TryParse(x)!);
        LocalPacks.Next(PackageVersion.TryParse("3.0.0")!, onFeed).ShouldBe("3.0.0-local.11");
        LocalPacks.Next(PackageVersion.TryParse("4.0.0")!, onFeed).ShouldBe("4.0.0-local.1");
    }

    [Fact]
    public void only_a_local_counter_is_a_local_pack()
    {
        LocalPacks.IsLocal("3.0.0-local.4").ShouldBeTrue();
        LocalPacks.IsLocal("3.0.0").ShouldBeFalse();
        LocalPacks.IsLocal("3.0.0-rc.1").ShouldBeFalse();
        LocalPacks.IsLocal("3.0.0-localized").ShouldBeFalse();
    }

    // ---- the plan --------------------------------------------------------------------------------------------------------

    [Fact]
    public void a_rehearsal_needs_no_bump_or_version_of_its_own_and_round_trips_through_the_export()
    {
        var parsed = PlanParser.Parse(Train);
        parsed.Errors.ShouldBeEmpty();
        parsed.Document.FindNode("jfx-pack")!.Rehearses.ShouldBe("rel-jasperfx");
        parsed.Document.FindNode("jfx-pack")!.Repo.ShouldBe("JasperFx/jasperfx");

        var again = PlanParser.Parse(PlanParser.Export(parsed.Document));
        again.Errors.ShouldBeEmpty();
        PlanParser.SameNode(again.Document.FindNode("jfx-pack")!, parsed.Document.FindNode("jfx-pack")!).ShouldBeTrue();
    }

    [Theory]
    [InlineData("rehearses: nobody", "rehearses unknown node 'nobody'")]
    [InlineData("rehearses: marten-takes-jasperfx", "not a publish")]
    public void a_rehearsal_names_a_real_publish_in_the_plan(string line, string error)
    {
        var parsed = PlanParser.Parse(Train.Replace("rehearses: rel-jasperfx", line));
        parsed.Errors.ShouldContain(x => x.Contains(error));
    }

    // ---- bumped_by (stoat#226) --------------------------------------------------------------------------------------------

    private const string ReleasePrBumps =
        """
        schema: 1
        plan: train
        nodes:
          - id: rel-jasperfx
            kind: publish
            package: JasperFx
            version: 3.0.0
          - id: marten-release-pr
            kind: pr
            repo: JasperFx/marten
            pr: 5
          - id: marten-takes-jasperfx
            kind: consume
            repo: JasperFx/marten
            package: JasperFx
            bumped_by: marten-release-pr
            depends_on: [rel-jasperfx]
        """;

    [Theory]
    [InlineData("bumped_by: marten-release-pr", "bumped_by: nobody", "is bumped_by unknown node 'nobody'")]
    [InlineData("bumped_by: marten-release-pr", "bumped_by: marten-takes-jasperfx", "is bumped_by itself")]
    [InlineData("    version: 3.0.0\n", "    version: 3.0.0\n    bumped_by: marten-release-pr\n", "'bumped_by' is for consume nodes")]
    public void bumped_by_names_another_node_of_the_plan_on_a_consume(string from, string to, string error)
        => PlanParser.Parse(ReleasePrBumps.Replace(from, to)).Errors.ShouldContain(x => x.Contains(error));

    [Fact]
    public void a_pin_another_node_bumps_says_which_node_and_asks_no_person_to_bump_it()
    {
        var nuGet = new NuGetStatusCache();
        nuGet.Upsert(new NuGetObservation("nuget.org", "JasperFx", ["3.0.0"], null, DateTimeOffset.UtcNow));
        var pins = new PackagePinCache();
        pins.Upsert(new PackagePin("JasperFx/marten", "JasperFx", "2.99.0", "Directory.Packages.props", DateTimeOffset.UtcNow, null));

        var view = PlanStatus.For(plan(ReleasePrBumps), ObservationStores.Empty() with { NuGet = nuGet, Pins = pins });

        var take = node(view, "marten-takes-jasperfx");
        take.BumpDue.ShouldBe("3.0.0");
        take.Detail.ShouldStartWith("3.0.0 has shipped: 'marten-release-pr' moves this pin");
        take.Pin!.BumpedBy.ShouldBe("marten-release-pr");
        PlanNeeds.Of(take).ShouldNotContain(NodeNeeds.Bump);

        var again = PlanParser.Parse(PlanParser.Export(plan(ReleasePrBumps).Document!));
        again.Document.FindNode("marten-takes-jasperfx")!.BumpedBy.ShouldBe("marten-release-pr");
    }

    [Fact]
    public void a_rehearsal_on_the_real_feed_is_refused()
    {
        var parsed = PlanParser.Parse(Train.Replace("    feed: local\n", ""));
        parsed.Errors.ShouldContain(x => x.Contains("on the same feed"));
    }

    // ---- status ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void a_rehearsal_is_done_by_any_local_pack_of_the_real_release_and_the_newest_decides()
    {
        var view = PlanStatus.For(plan(Train), stores(["2.99.0-local.3", "3.0.0-local.1", "3.0.0-local.2"], ["2.99.0"], "2.99.0"));

        var pack = node(view, "jfx-pack");
        pack.Status.ShouldBe("done");
        pack.Detail.ShouldBe("rehearsed 3.0.0 as 3.0.0-local.2");
        pack.Pack!.Next.ShouldBe("3.0.0-local.3");
        pack.Pack.Folder.ShouldBe("/feeds/local");
        pack.Pack.Repository.ShouldBe("JasperFx/jasperfx");

        var consume = node(view, "marten-takes-jasperfx");
        consume.BumpDue.ShouldBe("3.0.0-local.2");
        consume.Pin!.Branch.ShouldBe("10.0");
        consume.Pin.Replay.ShouldBe("local");
        node(view, "rel-jasperfx").RehearsedBy.ShouldBe("jfx-pack");
    }

    [Fact]
    public void a_pack_command_that_wrote_nothing_never_makes_the_node_done()
    {
        // The recipe's exit code is not evidence: only the package on the feed is.
        var view = PlanStatus.For(plan(Train), stores([], [], "2.99.0", new RepositoryPack("./build.sh Pack --version {version} --feed {feed}", null, [], "agent", DateTimeOffset.UtcNow)));

        var pack = node(view, "jfx-pack");
        pack.Status.ShouldBe("waiting");
        pack.Pack!.Next.ShouldBe("3.0.0-local.1");
        pack.Pack.Recipe.ShouldBe("./build.sh Pack --version {version} --feed {feed}");
    }

    [Fact]
    public void the_replay_is_due_once_the_real_release_ships_and_replayed_once_the_pin_reaches_it()
    {
        node(PlanStatus.For(plan(Train), stores(["3.0.0-local.2"], ["2.99.0", "3.0.0"], "3.0.0-local.2")), "marten-takes-jasperfx")
            .Pin!.ShouldSatisfyAllConditions(x => x.Replay.ShouldBe("due"), x => x.Real.ShouldBe("3.0.0"));

        var replayed = node(PlanStatus.For(plan(Train), stores(["3.0.0-local.2"], ["3.0.0"], "3.0.0")), "marten-takes-jasperfx");
        replayed.Pin!.Replay.ShouldBe("replayed");
        replayed.Status.ShouldBe("done");
    }

    [Fact]
    public void a_real_publish_whose_rehearsal_landed_is_a_persons_to_publish_and_a_rehearsed_pin_is_no_persons_bump()
    {
        var view = PlanStatus.For(plan(Train), stores(["3.0.0-local.1"], ["2.99.0"], "2.99.0"));

        node(view, "rel-jasperfx").Needs.ShouldContain(NodeNeeds.Publish);
        node(view, "marten-takes-jasperfx").Needs.ShouldNotContain(NodeNeeds.Bump);
    }

    // ---- the runner's decisions ------------------------------------------------------------------------------------------

    private static RunnerNode consume(string id, string? branch, string? replay, string? bump = "3.0.0-local.2", string? real = null, string package = "JasperFx",
        string? bumpedBy = null)
        => new(id, "consume", "waiting", true, null, Repo: "JasperFx/marten", BumpDue: bump,
            Pin: new ConsumePinView(package, null, branch, "2.99.0", replay is null ? null : "jfx-pack", replay, real, null, bumpedBy));

    private static readonly RunnerConfig marten = new(1, 3, "JasperFx/marten");

    private static PackageTrainDecision decide(params RunnerNode[] nodes)
        => PackageTrain.Decide(nodes, marten, new HashSet<string>(), new Dictionary<string, int>(), new Dictionary<string, string>(), null);

    [Fact]
    public void a_pack_is_only_this_checkouts_and_without_a_recipe_an_agent_works_it_out()
    {
        var ours = new RunnerNode("marten-pack", "publish", "waiting", true, null, Package: "Marten",
            Pack: new LocalPackView("local", "/feeds/local", "10.0.0", "10.0.0-local.1", null, "JasperFx/marten", null, null, null));
        var theirs = ours with { Id = "jfx-pack", Pack = ours.Pack! with { Repository = "JasperFx/jasperfx", Recipe = "x {version} {feed}" } };

        var decision = decide(ours, theirs);
        decision.Pack.ShouldBeEmpty();
        decision.PackByAgent.Single().NodeId.ShouldBe("marten-pack");

        decide(ours with { Pack = ours.Pack! with { Recipe = "./build.sh Pack --version {version} --feed {feed}" } })
            .Pack.Single().Version.ShouldBe("10.0.0-local.1");
    }

    [Fact]
    public void a_local_pin_is_never_committed_to_the_default_branch()
    {
        var decision = decide(consume("on-main", null, null));
        decision.Promote.ShouldBeEmpty();
        decision.Waiting.Single().Reason.ShouldBe(PackageTrain.NoBranch);
    }

    [Fact]
    public void a_real_release_due_on_the_default_branch_is_never_reported_as_a_local_pack()
    {
        // nov-5-releases: Weasel 9.49.0 shipped to nuget.org and wv-take-weasel, pinned on main, was told about a local pack.
        var decision = decide(consume("wv-take-weasel", null, null, bump: "9.49.0", package: "Weasel.Core"));
        decision.Promote.ShouldBeEmpty();
        decision.Waiting.ShouldNotContain(x => x.Reason.Contains("local pack"));
    }

    [Fact]
    public void a_real_release_due_on_the_default_branch_is_never_left_without_a_path()
    {
        // Every such pin in this repository goes into the one pin-bump PR; a local pack on the default branch still never does.
        var decision = decide(
            consume("wv-take-weasel", null, null, bump: "9.49.0", package: "Weasel.Core"),
            consume("wv-take-marten", null, null, bump: "9.58.0", package: "Marten"),
            consume("wv-take-local", null, null, bump: "3.0.0-local.2"));

        decision.BumpPr.ShouldBe([new PinEdit("wv-take-weasel", "Weasel.Core", null, "9.49.0"), new PinEdit("wv-take-marten", "Marten", null, "9.58.0")]);
        decision.Waiting.Single().ShouldBe(new SkippedNode("wv-take-local", PackageTrain.NoBranch));
        PinBumpPrs.Decide(decision.BumpPr, []).Kind.ShouldBe(PinBumpKind.Open);
    }

    [Fact]
    public void a_pin_another_node_bumps_never_gets_a_second_pr()
    {
        // The release PR moves every pin: bumped_by says so, and the runner neither opens a PR nor commits a pin for it.
        var decision = decide(
            consume("wv-take-weasel", null, null, bump: "9.49.0", package: "Weasel.Core", bumpedBy: "wv-release-pr"),
            consume("on-branch", "10.0", null, bumpedBy: "wv-release-pr"));

        decision.BumpPr.ShouldBeEmpty();
        decision.Promote.ShouldBeEmpty();
        decision.Waiting.Select(x => x.Reason).ShouldAllBe(x => x == PackageTrain.MovedBy("wv-release-pr"));
    }

    [Fact]
    public void a_later_poll_never_opens_a_second_pin_bump_pr()
    {
        var edits = new[] { new PinEdit("wv-take-weasel", "Weasel.Core", null, "9.49.0"), new PinEdit("wv-take-marten", "Marten", null, "9.58.0") };
        var open = new BranchPr(5400, "OPEN", "Bump Weasel.Core to 9.49.0", "https://github.com/JasperFx/wolverine/pull/5400");

        // A pin that came due since the PR opened rides the same PR.
        var action = PinBumpPrs.Decide(edits, [open]);
        action.Kind.ShouldBe(PinBumpKind.Update);
        action.Pr.ShouldBe(open);
    }

    [Fact]
    public void a_pin_bump_pr_a_person_closed_or_merged_is_never_opened_again_for_the_same_pins()
    {
        var edits = new[] { new PinEdit("wv-take-weasel", "Weasel.Core", null, "9.49.0") };
        var title = PinBumpPrs.TitleFor(edits);
        title.ShouldBe("Bump Weasel.Core to 9.49.0");

        PinBumpPrs.Decide(edits, [new BranchPr(5400, "CLOSED", title, "u")]).Kind.ShouldBe(PinBumpKind.Leave);
        PinBumpPrs.Decide(edits, [new BranchPr(5400, "MERGED", title, "u")]).Kind.ShouldBe(PinBumpKind.Leave);

        // A new release is a new title: a person who closed the last one is asked again, once, about this one.
        PinBumpPrs.Decide([new PinEdit("wv-take-weasel", "Weasel.Core", null, "9.50.0")], [new BranchPr(5400, "CLOSED", title, "u")]).Kind
            .ShouldBe(PinBumpKind.Open);
    }

    [Fact]
    public void pins_on_one_branch_move_in_one_commit()
    {
        var step = decide(consume("a", "10.0", "local"), consume("b", "10.0", null, package: "Weasel.Core")).Promote.Single();
        step.Branch.ShouldBe("10.0");
        step.Edits.Select(x => x.NodeId).ShouldBe(["a", "b"]);
    }

    [Fact]
    public void a_repository_is_never_replayed_while_one_of_its_rehearsed_pins_waits_on_a_release()
    {
        var decision = decide(consume("a", "10.0", "due", real: "3.0.0"), consume("b", "10.0", "local", package: "Weasel.Core"));
        decision.Replay.ShouldBeEmpty();
        decision.Waiting.ShouldContain(x => x.Reason.Contains("Weasel.Core"));

        var ready = decide(consume("a", "10.0", "due", real: "3.0.0"), consume("b", "10.0", "replayed", bump: null, real: "10.0.0", package: "Weasel.Core"));
        ready.Replay.Single().Edits.Single().ShouldBe(new PinEdit("a", "JasperFx", null, "3.0.0"));
    }

    // ---- moving a pin in a manifest --------------------------------------------------------------------------------------

    private const string Props =
        """
        <Project>
          <PropertyGroup>
            <WeaselVersion>9.47.1</WeaselVersion>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="JasperFx" Version="2.99.0" />
            <PackageVersion Include="Weasel.Core" Version="$(WeaselVersion)" />
          </ItemGroup>
        </Project>
        """;

    [Fact]
    public void a_pin_moves_in_place_and_nothing_else_in_the_file_changes()
    {
        var edited = PinEdits.Apply([("Directory.Packages.props", Props)], "JasperFx", "3.0.0-local.2")!;
        edited["Directory.Packages.props"].ShouldBe(Props.Replace("\"2.99.0\"", "\"3.0.0-local.2\""));

        var property = PinEdits.Apply([("Directory.Packages.props", Props)], "Weasel.Core", "10.0.0-local.1")!;
        property["Directory.Packages.props"].ShouldBe(Props.Replace("9.47.1", "10.0.0-local.1"));

        PinEdits.Apply([("Directory.Packages.props", Props)], "Marten", "10.0.0").ShouldBeNull();
    }

    [Fact]
    public void an_npm_pin_keeps_its_range_prefix()
    {
        var json = "{\n  \"dependencies\": {\n    \"@jasperfx/bobcat\": \"^0.9.0\"\n  }\n}";
        PinEdits.Apply([("package.json", json)], "@jasperfx/bobcat", "1.0.0")!["package.json"].ShouldBe(json.Replace("0.9.0", "1.0.0"));
    }

    [Fact]
    public void every_local_pack_left_in_a_manifest_is_found_before_a_push()
    {
        PinEdits.LocalVersionsIn(Props.Replace("2.99.0", "3.0.0-local.2").Replace("9.47.1", "10.0.0-local.1"))
            .ShouldBe(["10.0.0-local.1", "3.0.0-local.2"], ignoreOrder: true);
        PinEdits.LocalVersionsIn(Props).ShouldBeEmpty();
    }

    // ---- NuGet's view of the feed ----------------------------------------------------------------------------------------

    private const string MappedToNuGetOnly =
        """
        <configuration>
          <packageSources>
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
          </packageSources>
          <packageSourceMapping>
            <packageSource key="nuget.org"><package pattern="*" /></packageSource>
          </packageSourceMapping>
        </configuration>
        """;

    [Fact]
    public void a_folder_feed_no_mapping_names_is_inert()
    {
        var withSource = MappedToNuGetOnly.Replace("</packageSources>", "<add key=\"stoat-local\" value=\"/feeds/local\" /></packageSources>");
        NuGetSources.WhyNot(withSource, "/home/.nuget/NuGet", null, "/code/marten", "/feeds/local", "JasperFx")!.ShouldContain("maps no JasperFx");

        var mapped = withSource.Replace("</packageSourceMapping>", "<packageSource key=\"stoat-local\"><package pattern=\"*\" /></packageSource></packageSourceMapping>");
        NuGetSources.WhyNot(mapped, "/home/.nuget/NuGet", null, "/code/marten", "/feeds/local", "JasperFx").ShouldBeNull();

        NuGetSources.WhyNot(MappedToNuGetOnly, "/home/.nuget/NuGet", null, "/code/marten", "/feeds/local", "JasperFx")!.ShouldContain("stoat setup");
    }

    [Fact]
    public void a_checkout_that_clears_the_sources_hides_the_machines_feed()
    {
        var user = "<configuration><packageSources><add key=\"stoat-local\" value=\"/feeds/local\" /></packageSources></configuration>";
        var repo = "<configuration><packageSources><clear /><add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" /></packageSources></configuration>";
        NuGetSources.WhyNot(user, "/home", repo, "/code/marten", "/feeds/local", "JasperFx")!.ShouldContain("clears the inherited sources");
    }

    [Fact]
    public void setup_registers_the_feed_with_a_mapping_and_takes_back_only_what_it_added()
    {
        var root = Directory.CreateTempSubdirectory("stoat-nuget-setup").FullName;
        try
        {
            var config = Path.Combine(root, "NuGet.Config");
            var handWritten = MappedToNuGetOnly.Replace("</packageSources>", "  <add key=\"mine\" value=\"/feeds/mine\" />\n  </packageSources>");
            File.WriteAllText(config, handWritten);
            var options = new SetupOptions(Path.Combine(root, "claude"), null, "http://localhost:5526", false, false, "test", DateTimeOffset.UtcNow);
            var feeds = new Dictionary<string, string> { ["local"] = Path.Combine(root, "feed"), ["mine"] = "/feeds/mine" };

            var report = new SetupReport();
            NuGetSetup.Install(options, feeds, config, report);
            NuGetSources.WhyNot(File.ReadAllText(config), root, null, root, Path.Combine(root, "feed"), "JasperFx").ShouldBeNull();
            report.Notes.ShouldContain(x => x.Contains("already NuGet source 'mine'"));

            NuGetSetup.Uninstall(options, new SetupReport());
            var after = File.ReadAllText(config);
            after.ShouldNotContain("stoat-local");
            after.ShouldContain("key=\"mine\"");
            // The mapping setup added for the hand-written source goes too; the source itself is the person's.
            after.ShouldNotContain("<packageSource key=\"mine\">");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

/// <summary>Committing a pin to a branch nobody has checked out, and never to someone's dirty working copy (stoat#218, #219).</summary>
public class PinCommitsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("stoat-pin-commits").FullName;
    private readonly string _repo;

    public PinCommitsTests()
    {
        _repo = Path.Combine(_root, "marten");
        Directory.CreateDirectory(_repo);
        git(_repo, "init", "-q", "-b", "main");
        git(_repo, "config", "user.email", "test@example.com");
        git(_repo, "config", "user.name", "Test");
        File.WriteAllText(Path.Combine(_repo, "Directory.Packages.props"), "<Project><ItemGroup><PackageVersion Include=\"JasperFx\" Version=\"2.99.0\" /></ItemGroup></Project>");
        git(_repo, "add", ".");
        git(_repo, "commit", "-q", "-m", "first");
        git(_repo, "branch", "10.0");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static string git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Trim();
    }

    [Fact]
    public void a_pin_commits_to_a_branch_nobody_has_out_and_the_working_copy_never_moves()
    {
        File.WriteAllText(Path.Combine(_repo, "scratch.txt"), "a person's work in progress");
        var errors = new List<string>();

        var sha = PinCommits.Commit(_repo, "10.0", new Dictionary<string, string> { ["Directory.Packages.props"] = "pinned 3.0.0-local.1" }, "Pin JasperFx", errors);

        errors.ShouldBeEmpty();
        sha.ShouldNotBeNull();
        git(_repo, "rev-parse", "10.0").ShouldBe(sha);
        PinCommits.ReadCommitted(_repo, "10.0", "Directory.Packages.props").ShouldBe("pinned 3.0.0-local.1");
        git(_repo, "branch", "--show-current").ShouldBe("main");
        File.ReadAllText(Path.Combine(_repo, "Directory.Packages.props")).ShouldContain("2.99.0");
        File.Exists(Path.Combine(_repo, "scratch.txt")).ShouldBeTrue();
    }

    [Fact]
    public void an_uncommitted_edit_is_never_read_as_the_pin()
    {
        File.WriteAllText(Path.Combine(_repo, "Directory.Packages.props"), "an edit nobody committed");
        PinCommits.ReadCommitted(_repo, "main", "Directory.Packages.props")!.ShouldContain("2.99.0");
    }

    [Fact]
    public void a_branch_checked_out_with_the_manifest_dirty_is_never_committed_to()
    {
        File.WriteAllText(Path.Combine(_repo, "Directory.Packages.props"), "a person's edit");
        var errors = new List<string>();

        PinCommits.Commit(_repo, "main", new Dictionary<string, string> { ["Directory.Packages.props"] = "pinned" }, "Pin", errors).ShouldBeNull();

        errors.Single().ShouldContain("uncommitted changes");
        File.ReadAllText(Path.Combine(_repo, "Directory.Packages.props")).ShouldBe("a person's edit");
    }

    [Fact]
    public void a_branch_only_origin_has_is_created_locally_without_tracking()
    {
        var clone = Path.Combine(_root, "clone");
        git(_root, "clone", "-q", _repo, clone);

        PinCommits.LocalBranch(clone, "10.0").ShouldBe("refs/heads/10.0");
        git(clone, "config", "--get", "branch.10.0.remote").ShouldBeEmpty();
    }
}
