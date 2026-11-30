using System.Diagnostics;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#226 against real git repositories: a bare origin, a person's clone with a pin on the default branch and work of their own in it, and a
/// stub <c>gh</c> that records what it was asked and answers like GitHub. Then the PR the runner opened is recorded on a real Stoat host's plan.
/// </summary>
public class PinBumpPrIntegrationTests : IAsyncLifetime
{
    private const string Plan = "nov";
    private const string Repository = "JasperFx/app";
    private const string Branch = "stoat/bump-pins-nov";

    private const string Props =
        """
        <Project>
          <ItemGroup>
            <PackageVersion Include="Marten" Version="9.57.0" />
            <PackageVersion Include="Weasel.Core" Version="9.48.0" />
          </ItemGroup>
        </Project>
        """;

    private const string PersonsEdit = "<!-- a person's work in progress, never committed -->\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stoat-pin-bump", Guid.NewGuid().ToString("N"));
    private string _origin = null!;
    private string _checkout = null!;
    private string _gh = null!;
    private string _ghLog = null!;
    private StoatHost _host = null!;

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        git(seed, "init", "-q", "-b", "main");
        git(seed, "config", "user.email", "test@example.com");
        git(seed, "config", "user.name", "Test");
        File.WriteAllText(Path.Combine(seed, "Directory.Packages.props"), Props);
        git(seed, "add", "-A");
        git(seed, "commit", "-q", "-m", "base");

        _origin = Path.Combine(_root, "origin.git");
        git(_root, "clone", "-q", "--bare", seed, _origin);

        _checkout = Path.Combine(_root, "app");
        git(_root, "clone", "-q", _origin, _checkout);
        git(_checkout, "config", "user.email", "person@example.com");
        git(_checkout, "config", "user.name", "Person");
        File.AppendAllText(Path.Combine(_checkout, "Directory.Packages.props"), PersonsEdit);

        // A stub gh: one PR once `pr create` has run, none before; every call is logged a line each.
        _ghLog = Path.Combine(_root, "gh.log");
        _gh = Path.Combine(_root, "gh");
        var opened = Path.Combine(_root, "gh-opened");
        File.WriteAllText(_gh,
            $$"""
              #!/bin/sh
              echo "$*" >> '{{_ghLog}}'
              case "$1 $2" in
                "pr list")
                  if [ -f '{{opened}}' ]; then
                    echo '[{"number":40,"state":"OPEN","title":"Bump Weasel.Core to 9.49.0","url":"https://github.com/{{Repository}}/pull/40"}]'
                  else
                    echo '[]'
                  fi ;;
                "repo view") echo main ;;
                "pr create") touch '{{opened}}'; echo 'https://github.com/{{Repository}}/pull/40' ;;
                *) echo "unexpected: $*" >&2; exit 1 ;;
              esac
              """);
        File.SetUnixFileMode(_gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        _host = await StoatHost.StartAsync("pin-bump-pr");
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static string git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}");
        return output.Trim();
    }

    [Fact]
    public async Task the_pin_bump_pr_never_touches_the_default_branch_or_a_persons_working_copy()
    {
        var originMain = git(_origin, "rev-parse", "main");
        var localMain = git(_checkout, "rev-parse", "HEAD");
        var runner = new RunPlanCommand { GhExecutable = _gh };
        var input = new RunPlanInput { PlanSlug = Plan };
        PinEdit[] edits = [new("wv-take-weasel", "Weasel.Core", null, "9.49.0")];

        runner.BumpPinsByPr(_checkout, input, Repository, edits);
        // A later poll finds the open PR and opens no second one.
        runner.BumpPinsByPr(_checkout, input, Repository, edits);

        // The branch on origin carries exactly the one-line pin edit, cut from the default branch.
        git(_origin, "rev-parse", "--verify", $"refs/heads/{Branch}").ShouldNotBeEmpty();
        git(_origin, "merge-base", "main", Branch).ShouldBe(originMain);
        git(_origin, "diff", "--numstat", "main", Branch).ShouldBe("1\t1\tDirectory.Packages.props");
        git(_origin, "diff", "main", Branch).ShouldContain("+    <PackageVersion Include=\"Weasel.Core\" Version=\"9.49.0\" />");

        // Nothing reached the default branch, and the person's checkout is exactly as they left it.
        git(_origin, "rev-parse", "main").ShouldBe(originMain);
        git(_checkout, "rev-parse", "HEAD").ShouldBe(localMain);
        git(_checkout, "branch", "--show-current").ShouldBe("main");
        File.ReadAllText(Path.Combine(_checkout, "Directory.Packages.props")).ShouldBe(Props + PersonsEdit);

        File.ReadAllLines(_ghLog).Count(x => x.StartsWith("pr create")).ShouldBe(1);

        // The PR it opened, then found, is what the consume node rides.
        var recorded = runner.BumpPrsToRecord.ShouldHaveSingleItem();
        recorded.ShouldBe(new RunPlanCommand.BumpPrToRecord("wv-take-weasel", Repository, 40, $"https://github.com/{Repository}/pull/40"));

        // ... and reaches the plan: the sweep observes it, and the node's merge policy applies to it.
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan,
            $"""
             schema: 1
             plan: {Plan}
             nodes:
               - id: weasel-ship
                 kind: publish
                 package: Weasel.Core
                 version: 9.49.0
               - id: wv-take-weasel
                 kind: consume
                 repo: {Repository}
                 package: Weasel.Core
                 depends_on: [weasel-ship]
             """, "seed"), ct)).Succeeded.ShouldBeTrue();
        var record = new RecordBumpPr(Plan, recorded.NodeId, recorded.Repo, recorded.Number, recorded.Url, "stoat run-plan");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(record, ct)).EventsAppended.ShouldBe(1);
        (await _host.Bus.InvokeAsync<PlanCommandResult>(record, ct)).EventsAppended.ShouldBe(0);

        var registry = await _host.Plans.LoadAsync(ct);
        GitHubPoller.CollectReferences(registry.All())[Repository].ShouldContain(40);

        await _host.Recorder.RecordAsync(new GitHubObservation($"{Repository}#40", "pr", "open", "Bump Weasel.Core to 9.49.0", [], [], [], false,
            DateTimeOffset.UtcNow, Checks: "success", Mergeable: "mergeable", HeadSha: "abc1234", Base: "main"), ct);

        var node = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))[Plan].Nodes.Single(x => x.Id == "wv-take-weasel");
        node.Prs.ShouldNotBeNull().ShouldHaveSingleItem().Number.ShouldBe(40);
        node.Merge.ShouldBe("manual-review");
    }
}
