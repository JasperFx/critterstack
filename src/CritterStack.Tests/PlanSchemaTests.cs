using CritterStack.Coordination;
using Shouldly;

namespace CritterStack.Tests;

public class PlanSchemaTests
{
    private static PlanParseResult parse(string yaml) => PlanParser.Parse(yaml);

    private static PlanDocument parseValid(string yaml)
    {
        var result = PlanParser.Parse(yaml);
        result.Errors.ShouldBeEmpty();
        return result.Document!;
    }

    // A tiny well-formed document the failure tests mutate from.
    private const string Minimal =
        """
        schema: 1
        plan: tiny
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: fix-it
            kind: issue
            repo: bobcat
        """;

    [Fact]
    public void parses_the_epics_own_plan()
    {
        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Plans", "agent-coordination-epic.yaml"));
        var document = parseValid(yaml);

        document.Plan.ShouldBe("agent-coordination-epic");
        document.Title.ShouldBe("AI Agent Coordination in critterstack");
        document.Nodes.Count.ShouldBe(10);

        var publish = document.FindNode("publish-sqlite-store")!;
        publish.Kind.ShouldBe(PlanNodeKind.Publish);
        publish.Package.ShouldBe("JasperFx.Events.Sqlite");
        publish.Bump.ShouldBe(BumpKind.Minor);
        publish.Feed.ShouldBe("nuget.org"); // the default, no feed declared

        var consume = document.FindNode("consume-sqlite-store")!;
        consume.Repo.ShouldBe("JasperFx/bobcat"); // alias resolved at parse time

        var gate = document.FindNode("monitor-suite-green")!;
        gate.Kind.ShouldBe(PlanNodeKind.TestRunGate);
        gate.DependsOn.ShouldBe(["mcp-tools", "dag-view", "nuget-observer"]);
    }

    [Fact]
    public void issues_may_be_planned_before_they_exist()
    {
        var document = parseValid(Minimal);
        var node = document.Nodes.Single();

        node.Issue.ShouldBeNull(); // unbound until an agent materializes it
        node.Merge.ShouldBe(MergePolicy.ManualReview); // never merge-on-green by omission
        node.Title.ShouldBe("fix-it"); // falls back to the id
    }

    [Fact]
    public void dependency_order_always_puts_upstream_first()
    {
        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Plans", "agent-coordination-epic.yaml"));
        var ordered = parseValid(yaml).InDependencyOrder;

        var position = ordered.Select((node, index) => (node.Id, index)).ToDictionary(x => x.Id, x => x.index);
        foreach (var node in ordered)
        {
            foreach (var dependency in node.DependsOn)
            {
                position[dependency].ShouldBeLessThan(position[node.Id],
                    $"'{dependency}' should sort before '{node.Id}'");
            }
        }
    }

    [Fact]
    public void a_dependency_cycle_is_reported_with_its_path()
    {
        var result = parse(
            """
            schema: 1
            plan: cyclic
            nodes:
              - id: a
                kind: test-run-gate
                depends_on: [c]
              - id: b
                kind: test-run-gate
                depends_on: [a]
              - id: c
                kind: test-run-gate
                depends_on: [b]
            """);

        result.Succeeded.ShouldBeFalse();
        result.Errors.ShouldContain(x => x.Contains("dependency cycle") && x.Contains("->"));
    }

    [Fact]
    public void gathers_every_error_instead_of_stopping_at_the_first()
    {
        var result = parse(
            """
            schema: 2
            plan: Bad Slug
            nodes:
              - id: pub
                kind: publish
              - id: pub
                kind: consume
                repo: nowhere
                package: X
              - id: who
                kind: issue
                repo: JasperFx/bobcat
                depends_on: [ghost, who]
            """);

        result.Succeeded.ShouldBeFalse();
        result.Errors.ShouldContain(x => x.Contains("unknown schema version 2"));
        result.Errors.ShouldContain(x => x.Contains("plan slug 'Bad Slug'"));
        result.Errors.ShouldContain(x => x.Contains("publish nodes need a 'package'"));
        result.Errors.ShouldContain(x => x.Contains("publish nodes need a 'bump'"));
        result.Errors.ShouldContain(x => x.Contains("id 'pub' is declared more than once"));
        result.Errors.ShouldContain(x => x.Contains("repo alias 'nowhere' is not declared"));
        result.Errors.ShouldContain(x => x.Contains("depends on unknown node 'ghost'"));
        result.Errors.ShouldContain(x => x.Contains("depends on itself"));
    }

    [Fact]
    public void fields_that_do_not_apply_to_a_kind_are_refused()
    {
        var result = parse(
            """
            schema: 1
            plan: confused
            nodes:
              - id: gate
                kind: test-run-gate
                package: Should.Not.Be.Here
              - id: ship
                kind: publish
                package: X
                bump: fix
                merge: merge-on-green
            """);

        result.Succeeded.ShouldBeFalse();
        result.Errors.ShouldContain(x => x.Contains("node 'gate'") && x.Contains("'package' does not apply"));
        result.Errors.ShouldContain(x => x.Contains("node 'ship'") && x.Contains("'merge' does not apply"));
    }

    [Fact]
    public void a_publish_node_may_declare_an_exact_version_instead_of_a_bump()
    {
        // A bump is measured from a baseline captured at first observation, so it can only mean
        // "the next release after today" — an exact version is the only way to express a hop
        // that ALREADY landed. Plans spanning finished and unfinished work need both, and
        // classifyPublish has always branched on Version first; only validation disagreed.
        var document = parseValid(
            """
            schema: 1
            plan: shipped
            nodes:
              - id: already-out
                kind: publish
                package: Fisher
                version: 0.8.0
            """);

        var node = document.FindNode("already-out")!;
        node.Version.ShouldBe("0.8.0");
        node.Bump.ShouldBeNull();
    }

    [Fact]
    public void a_publish_node_with_neither_bump_nor_version_is_still_refused()
    {
        var result = parse(
            """
            schema: 1
            plan: undeclared
            nodes:
              - id: vague
                kind: publish
                package: Fisher
            """);

        result.Succeeded.ShouldBeFalse();
        result.Errors.Single().ShouldContain("'bump' (fix, minor, major), an exact 'version' or the publish it 'rehearses'");
    }

    [Fact]
    public void an_unknown_key_is_an_error_not_a_shrug()
    {
        // depends_on misspelled — silently ignoring it would erase a dependency edge.
        var result = parse(
            """
            schema: 1
            plan: typo
            nodes:
              - id: a
                kind: test-run-gate
              - id: b
                kind: test-run-gate
                depend_on: [a]
            """);

        result.Succeeded.ShouldBeFalse();
        result.Errors.Single().ShouldContain("unknown key 'depend_on'");
        result.Errors.Single().ShouldNotContain("PlanDto"); // internals never reach the wire
    }

    [Fact]
    public void unknown_enum_values_name_the_alternatives()
    {
        var result = parse(
            """
            schema: 1
            plan: enums
            nodes:
              - id: a
                kind: shipment
              - id: b
                kind: publish
                package: X
                bump: patch
            """);

        result.Errors.ShouldContain(x => x.Contains("unknown kind 'shipment'") && x.Contains("test-run-gate"));
        result.Errors.ShouldContain(x => x.Contains("unknown bump 'patch'") && x.Contains("fix, minor, major"));
    }

    [Fact]
    public void a_literal_org_slash_name_repo_needs_no_alias()
    {
        var document = parseValid(
            """
            schema: 1
            plan: literal
            nodes:
              - id: a
                kind: issue
                repo: OtherOrg/other-repo
            """);

        document.Nodes.Single().Repo.ShouldBe("OtherOrg/other-repo");
    }

    [Fact]
    public void anchor_must_be_an_issue_reference()
    {
        parse(Minimal.Replace("plan: tiny", "plan: tiny\nanchor: not-an-issue-ref"))
            .Errors.ShouldContain(x => x.Contains("org/repo#123"));

        parseValid(Minimal.Replace("plan: tiny", "plan: tiny\nanchor: JasperFx/bobcat#90"))
            .Anchor.ShouldBe("JasperFx/bobcat#90");
    }

    // ------------------------------------------------------- the branch a consume node's pin is read from

    private const string Train =
        """
        schema: 1
        plan: net11
        repos:
          jasperfx: JasperFx/jasperfx
          wolverine:
            repo: JasperFx/wolverine
            branch: net11
        nodes:
          - id: take-jasperfx
            kind: consume
            repo: jasperfx
            package: JasperFx
          - id: take-wolverine
            kind: consume
            repo: wolverine
            package: JasperFx
          - id: take-literal
            kind: consume
            repo: JasperFx/wolverine
            package: JasperFx.Events
          - id: take-elsewhere
            kind: consume
            repo: wolverine
            package: JasperFx.Core
            branch: net11-core
        """;

    [Fact]
    public void a_repo_is_a_plain_alias_or_a_mapping_naming_the_branch_its_pins_are_read_from()
    {
        var document = parseValid(Train);

        document.Repos.ShouldBe(new Dictionary<string, string> { ["jasperfx"] = "JasperFx/jasperfx", ["wolverine"] = "JasperFx/wolverine" });
        document.RepoBranches.ShouldBe(new Dictionary<string, string> { ["JasperFx/wolverine"] = "net11" });

        document.BranchFor(document.FindNode("take-jasperfx")!).ShouldBeNull(); // the remote's default branch, as before
        document.BranchFor(document.FindNode("take-wolverine")!).ShouldBe("net11");
        // The branch belongs to the repository, however a node names it.
        document.BranchFor(document.FindNode("take-literal")!).ShouldBe("net11");
    }

    [Fact]
    public void a_consume_node_names_its_own_branch_over_its_repos()
    {
        var document = parseValid(Train);
        var node = document.FindNode("take-elsewhere")!;

        node.Branch.ShouldBe("net11-core");
        document.BranchFor(node).ShouldBe("net11-core");
        // The override is that node's alone: its sibling on the same repo still reads the repo's branch.
        document.FindNode("take-wolverine")!.Branch.ShouldBeNull();
    }

    [Fact]
    public void a_repo_mapping_of_the_wrong_shape_is_an_error_not_a_guess()
    {
        var result = parse(
            """
            schema: 1
            plan: shapes
            repos:
              a:
                repo: JasperFx/a
                branhc: net11
              b:
                branch: net11
              c: [JasperFx/c]
              d:
                repo: JasperFx/d
                branch: "bad..name"
              e:
                repo: JasperFx/shared
                branch: one
              f:
                repo: JasperFx/shared
                branch: two
            nodes:
              - id: gate
                kind: test-run-gate
            """);

        // Every problem at once, each naming the alias: a typo in a key is never a branch silently not read.
        result.Errors.ShouldContain("repo alias 'a': unknown key 'branhc' (repo, branch)");
        result.Errors.ShouldContain("repo alias 'b' needs a 'repo' (org/name)");
        result.Errors.ShouldContain("repo alias 'c' must be 'org/name' or { repo: org/name, branch: … }");
        result.Errors.ShouldContain("repo alias 'd': branch 'bad..name' is not a name git takes");
        result.Errors.ShouldContain("repo alias 'f': 'JasperFx/shared' is already declared with branch 'one'");
    }

    [Fact]
    public void branch_is_for_consume_nodes_alone()
    {
        parse(Minimal.Replace("repo: bobcat", "repo: bobcat\n    branch: net11"))
            .Errors.ShouldContain("node 'fix-it': 'branch' is for consume nodes");

        parse(
            """
            schema: 1
            plan: tiny
            nodes:
              - id: take
                kind: consume
                repo: JasperFx/bobcat
                package: JasperFx
                branch: "no spaces"
            """).Errors.ShouldContain("node 'take': branch 'no spaces' is not a name git takes");
    }

    [Fact]
    public void the_pin_branch_is_the_nodes_then_the_repos_then_the_plans_integration_branch_then_the_default()
    {
        // Decided 2026-10-22: the plan's integration branch implies the pin branch, in every repository of the plan.
        var document = parseValid(Train.Replace("plan: net11\n", "plan: net11\nbranch: net11-train\n"));

        document.PinBranchFor(document.FindNode("take-elsewhere")!).ShouldBe(new PinBranch("net11-core", false)); // the node's own
        document.PinBranchFor(document.FindNode("take-wolverine")!).ShouldBe(new PinBranch("net11", false));      // its repo's
        document.PinBranchFor(document.FindNode("take-jasperfx")!).ShouldBe(new PinBranch("net11-train", true));  // the plan's, implied

        // No integration branch: the default branch, as before.
        var plain = parseValid(Train);
        plain.PinBranchFor(plain.FindNode("take-jasperfx")!).ShouldBe(new PinBranch(null, false));
    }

    [Fact]
    public void a_repos_branch_may_be_main_where_the_integration_branch_may_not()
    {
        // Reading main by name is harmless; landing work on it unattended is not. Two rules because
        // the consequences differ.
        parseValid(Train.Replace("branch: net11\n", "branch: main\n")).RepoBranches["JasperFx/wolverine"].ShouldBe("main");
    }

    [Fact]
    public void the_export_writes_the_mapping_form_only_for_a_repo_with_a_branch()
    {
        var document = parseValid(Train);
        var yaml = PlanParser.Export(document);

        yaml.ShouldContain("  jasperfx: JasperFx/jasperfx\n");
        yaml.ShouldContain("  wolverine:\n    repo: JasperFx/wolverine\n    branch: net11\n");
        yaml.ShouldContain("branch: net11-core");

        var again = parseValid(yaml);
        again.RepoBranches.ShouldBe(document.RepoBranches);
        again.FindNode("take-elsewhere")!.Branch.ShouldBe("net11-core");
        again.FindNode("take-wolverine")!.Branch.ShouldBeNull();
    }

    // ------------------------------------------------------------------- critterstack#33

    [Fact]
    public void a_parse_error_names_the_node_it_is_in_and_what_to_do_about_a_colon()
    {
        var result = parse(Minimal + "\n  - id: second\n    kind: issue\n    repo: bobcat\n    brief: Note: keep the signature\n");

        var error = result.Errors.ShouldHaveSingleItem();
        error.ShouldContain("(node 'second')");
        error.ShouldContain("the value of 'brief' has ': ' in it: quote it, or write it as a | block");
    }

    [Fact]
    public void a_one_line_brief_cut_short_at_a_comment_is_never_silent()
    {
        var result = parse(Minimal + "\n    brief: issues #327-#329 are closed, and the rest #stays\n");

        result.Succeeded.ShouldBeTrue();
        result.Document!.Nodes.Single().Brief.ShouldBe("issues");
        result.Warnings.ShouldHaveSingleItem().ShouldBe(
            "node 'fix-it': its brief is cut at ' #', where YAML starts a comment — write it as a | block, or quote it");
    }

    [Fact]
    public void a_one_line_title_cut_short_at_a_comment_is_never_silent()
    {
        // Seen 2026-12-03: a stored title read "6.0 Kafka backport PR (#6132," because the rest was a YAML comment.
        var result = parse(Minimal + "\n    title: 6.0 Kafka backport PR (#6132, #6126 and #6128)\n");

        result.Document!.Nodes.Single().Title.ShouldBe("6.0 Kafka backport PR (#6132,");
        result.Warnings.ShouldHaveSingleItem().ShouldBe(
            "node 'fix-it': its title is cut at ' #', where YAML starts a comment — quote it");
    }

    [Fact]
    public void a_comment_after_a_value_that_is_not_prose_is_the_authors_and_never_warned_about()
    {
        parse(Minimal + "\n    issue: 74  # the bug\n").Warnings.ShouldBeEmpty();
        parse(Minimal + "\n    title: \"Kafka backport (#6132)\"\n").Warnings.ShouldBeEmpty();
    }

    [Fact]
    public void a_brief_in_a_block_or_quotes_is_never_warned_about()
    {
        parse(Minimal + "\n    brief: |\n      issues #327-#329 are closed\n").Warnings.ShouldBeEmpty();
        parse(Minimal + "\n    brief: \"issues #327 are closed\"\n").Warnings.ShouldBeEmpty();
        parse(Minimal + "\n    brief: issue#327 is closed\n").Warnings.ShouldBeEmpty();
    }

    [Fact]
    public void a_plain_brief_running_over_lines_is_warned_about_a_comment_on_any_of_them()
    {
        var result = parse(Minimal + "\n    brief: the first line\n      and the second #with a comment\n");

        result.Warnings.ShouldHaveSingleItem().ShouldStartWith("node 'fix-it'");
    }
}
