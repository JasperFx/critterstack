using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Shouldly;

namespace CritterStack.Tests;

/// <summary>
/// From nov-5-releases: Polecat 5.49.0 took JasperFx 2.100.1 mid-train, Wolverine's release pinned 2.100.0, NuGet lifted the
/// runtime under Polecat's projects and the generator stayed behind (jasperfx#1138). `wv-take-jasperfx` measured against the 2.100.0
/// publish and read done.
/// </summary>
public class VersionSkewTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 5, 18, 0, 0, TimeSpan.Zero);

    private static RegisteredPlan plan(string yaml)
    {
        var result = PlanParser.Parse(yaml);
        result.Errors.ShouldBeEmpty();
        return new RegisteredPlan("releases", PlanSource.Store, result.Document, null, At, []);
    }

    private static ObservationStores stores(IEnumerable<(string Repo, string Package, string Version)> pins, params (string Package, string[] Versions)[] feeds)
    {
        var cache = new PackagePinCache();
        foreach (var (repo, package, version) in pins)
            cache.Upsert(new PackagePin(repo, package, version, "Directory.Packages.props", At));

        var nuGet = new NuGetStatusCache();
        foreach (var (package, versions) in feeds)
            nuGet.Upsert(new NuGetObservation("nuget.org", package, versions, null, At));

        return ObservationStores.Empty() with { Pins = cache, NuGet = nuGet };
    }

    // ------------------------------------------------------------- layer 1: the newest publish of the package in the plan

    private const string TwoJasperFxReleases =
        """
        schema: 1
        plan: releases
        nodes:
          - id: jfx-publish
            kind: publish
            package: JasperFx
            feed: nuget.org
            version: 2.100.0
          - id: jfx-publish-2
            kind: publish
            package: JasperFx
            feed: nuget.org
            version: 2.100.1
          - id: wv-take-jasperfx
            kind: consume
            repo: JasperFx/wolverine
            package: JasperFx
            depends_on: [jfx-publish]
        """;

    [Fact]
    public void a_consume_pinned_below_a_newer_publish_of_its_package_in_the_plan_never_reads_done()
    {
        var view = PlanStatus.For(plan(TwoJasperFxReleases),
            stores([("JasperFx/wolverine", "JasperFx", "2.100.0")], ("JasperFx", ["2.99.0", "2.100.0", "2.100.1"])));

        var take = view.Nodes.Single(x => x.Id == "wv-take-jasperfx");
        take.Status.ShouldBe("waiting");
        take.Detail.ShouldBe("2.100.1 has shipped: bump this pin (pinned 2.100.0)");
        take.BumpDue.ShouldBe("2.100.1");
    }

    [Fact]
    public void a_consume_measures_against_its_own_publish_until_the_newer_one_ships()
    {
        var view = PlanStatus.For(plan(TwoJasperFxReleases),
            stores([("JasperFx/wolverine", "JasperFx", "2.100.0")], ("JasperFx", ["2.99.0", "2.100.0"])));

        var take = view.Nodes.Single(x => x.Id == "wv-take-jasperfx");
        take.Status.ShouldBe("done");
        take.Detail.ShouldBe("pinned 2.100.0 (published 2.100.0)");
    }

    [Fact]
    public void a_newer_major_in_the_plan_never_asks_a_consume_to_jump_majors()
    {
        // A plan carrying the 2.x maintenance release and the 3.0 train: a 2.x consumer is not behind 3.0.
        var yaml = TwoJasperFxReleases.Replace("version: 2.100.1", "version: 3.0.0");
        var view = PlanStatus.For(plan(yaml),
            stores([("JasperFx/wolverine", "JasperFx", "2.100.0")], ("JasperFx", ["2.100.0", "3.0.0"])));

        view.Nodes.Single(x => x.Id == "wv-take-jasperfx").Status.ShouldBe("done");
    }

    [Fact]
    public void a_local_pack_is_never_a_newer_release_for_a_consume()
    {
        // A rehearsal on a folder feed packs 2.100.1-local.3; that is not a release anyone can pin from nuget.org.
        var yaml =
            """
            schema: 1
            plan: releases
            nodes:
              - id: jfx-publish
                kind: publish
                package: JasperFx
                feed: nuget.org
                version: 2.100.0
              - id: jfx-real
                kind: publish
                package: JasperFx
                feed: nuget.org
                version: 2.100.1
              - id: jfx-local
                kind: publish
                package: JasperFx
                feed: local
                rehearses: jfx-real
              - id: wv-take-jasperfx
                kind: consume
                repo: JasperFx/wolverine
                package: JasperFx
                depends_on: [jfx-publish]
            """;
        var observed = stores([("JasperFx/wolverine", "JasperFx", "2.100.0")], ("JasperFx", ["2.100.0"]));
        observed.NuGet.Upsert(new NuGetObservation("local", "JasperFx", ["2.100.1-local.3"], null, At));

        PlanStatus.For(plan(yaml), observed).Nodes.Single(x => x.Id == "wv-take-jasperfx").Status.ShouldBe("done");
    }

    // ------------------------------------------------------------- layer 2: a version diamond

    private const string Diamond =
        """
        schema: 1
        plan: releases
        nodes:
          - id: jfx-publish
            kind: publish
            package: JasperFx
            feed: nuget.org
            version: 2.100.0
          - id: pc-take-jasperfx
            kind: consume
            repo: JasperFx/polecat
            package: JasperFx
            depends_on: [jfx-publish]
          - id: pc-publish
            kind: publish
            repo: JasperFx/polecat
            package: Polecat
            feed: nuget.org
            version: 5.49.0
            depends_on: [pc-take-jasperfx]
          - id: wv-take-jasperfx
            kind: consume
            repo: JasperFx/wolverine
            package: JasperFx
            depends_on: [jfx-publish]
          - id: wv-take-polecat
            kind: consume
            repo: JasperFx/wolverine
            package: Polecat
            depends_on: [pc-publish]
        """;

    private static ObservationStores diamondStores(string wolverinePinsJasperFx)
        => stores(
            [
                // Polecat took 2.100.1, which this plan does not publish (it shipped from elsewhere mid-train).
                ("JasperFx/polecat", "JasperFx", "2.100.1"),
                ("JasperFx/wolverine", "JasperFx", wolverinePinsJasperFx),
                ("JasperFx/wolverine", "Polecat", "5.49.0")
            ],
            ("JasperFx", ["2.100.0", "2.100.1"]), ("Polecat", ["5.48.0", "5.49.0"]));

    [Fact]
    public void a_repository_pinning_a_package_below_what_one_of_its_upstream_releases_needs_is_never_silent()
    {
        var view = PlanStatus.For(plan(Diamond), diamondStores("2.100.0"));

        var take = view.Nodes.Single(x => x.Id == "wv-take-jasperfx");
        // A warning, never a status change: the pin did catch up to the publish it is linked to.
        take.Status.ShouldBe("done");
        take.VersionSkew.ShouldBe(["Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0"]);
        take.Needs.ShouldContain(NodeNeeds.Align);

        var align = view.Needs!.Actions.Single(x => x.Kind == NodeNeeds.Align);
        align.Items.Single().ShouldBe(new PlanNeedItem("Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0", "wv-take-jasperfx",
            Repository: "JasperFx/wolverine"));

        // Only the low pin carries it.
        view.Nodes.Where(x => x.Id != "wv-take-jasperfx").ShouldAllBe(x => x.VersionSkew == null);
    }

    [Fact]
    public void a_repository_that_pins_at_least_what_its_upstream_needs_carries_no_warning()
    {
        var view = PlanStatus.For(plan(Diamond), diamondStores("2.100.1"));

        view.Nodes.ShouldAllBe(x => x.VersionSkew == null);
        view.Needs?.Actions.ShouldNotContain(x => x.Kind == NodeNeeds.Align);
    }

    [Fact]
    public void the_diamond_is_read_without_a_release_shipped_yet()
    {
        // Before Polecat 5.49.0 ships, the warning names its release by its node: the time to see it is before the release PR merges.
        var observed = diamondStores("2.100.0");
        observed.NuGet.Upsert(new NuGetObservation("nuget.org", "Polecat", ["5.48.0"], null, At));
        var yaml = Diamond.Replace("version: 5.49.0", "bump: minor");
        yaml.ShouldNotBe(Diamond);

        var take = PlanStatus.For(plan(yaml), observed).Nodes.Single(x => x.Id == "wv-take-jasperfx");
        take.VersionSkew.ShouldBe(["Polecat's release ('pc-publish') needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0"]);
    }
}
