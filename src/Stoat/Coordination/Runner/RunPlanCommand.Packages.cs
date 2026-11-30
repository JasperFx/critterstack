using System.Diagnostics;
using System.Text.Json;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.NuGet;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Repositories;
using Stoat.Console.Repositories;

namespace Stoat.Coordination.Runner;

/// <summary>
/// The package train's orchestration (stoat#217, #218, #219, #220): packs, pin commits, the replay and its push. Every decision is
/// <see cref="PackageTrain.Decide"/>'s; this is the processes and git.
/// </summary>
public partial class RunPlanCommand
{
    private sealed record RunningPack(PackStep Step, Process Process, string Worktree, string Log, DateTimeOffset Started);

    private readonly Dictionary<string, RunningPack> _packs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _packAttempts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _trainSaid = new(StringComparer.Ordinal);
    private IReadOnlyList<LocalPin> _localPins = [];
    private IReadOnlyDictionary<string, string> _repoBranches = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The branch a pack starts from, by node, for an agent that packs (it is cut from it, like any worktree).</summary>
    private readonly Dictionary<string, string> _packStart = new(StringComparer.Ordinal);

    /// <summary>One poll of the train: reap what finished, read the committed pins back, then pack, promote and replay.</summary>
    private void stepPackageTrain(string projectDir, RunPlanInput input, IReadOnlyList<RunnerNode> nodes, RunnerConfig config, bool halted,
        IReadOnlySet<string> busy)
    {
        reapPacks(nodes);
        _localPins = readLocalPins(projectDir, nodes, config);
        if (halted) return;

        var decision = PackageTrain.Decide(nodes, config, busy.Concat(_packs.Keys).ToHashSet(StringComparer.Ordinal), _packAttempts, _repoBranches, _integration);
        foreach (var wait in decision.Waiting) sayOnce($"wait|{wait.NodeId}|{wait.Reason}", $"  ⧗ {wait}");

        if (_packs.Count == 0 && decision.Pack.FirstOrDefault() is { } pack) startPack(projectDir, input, pack);
        foreach (var step in decision.Promote) movePins(projectDir, input, nodes, step, replay: false);
        foreach (var step in decision.Replay) movePins(projectDir, input, nodes, step, replay: true);
        if (decision.BumpPr.Count > 0 && config.ProjectRepository is { } repository && DateTimeOffset.UtcNow - _bumpCheckedAt >= BumpCheckEvery)
        {
            _bumpCheckedAt = DateTimeOffset.UtcNow;
            BumpPinsByPr(projectDir, input, repository, decision.BumpPr);
        }
    }

    private DateTimeOffset _bumpCheckedAt = DateTimeOffset.MinValue;

    /// <summary>How often the pin-bump PR is looked at: each look asks GitHub, and a release does not need the poll's pace.</summary>
    private static readonly TimeSpan BumpCheckEvery = TimeSpan.FromMinutes(2);

    /// <summary>A pin-bump PR a consume node rides, waiting to be recorded on the plan (stoat#226).</summary>
    internal sealed record BumpPrToRecord(string NodeId, string Repo, int Number, string Url);

    private readonly List<BumpPrToRecord> _bumpPrsToRecord = [];

    /// <summary>What the next poll records on the plan: the open pin-bump PR, for every consume node it carries.</summary>
    internal IReadOnlyList<BumpPrToRecord> BumpPrsToRecord => _bumpPrsToRecord;

    /// <summary>
    /// Record each consume node's pin-bump PR on the plan (stoat#226), so the sweep observes it and the node's merge policy applies. The same
    /// PR appends nothing, so recording it on every look is safe. A Stoat that cannot take it costs the record, never the PR.
    /// </summary>
    private async Task recordBumpPrs(HttpClient http, RunPlanInput input)
    {
        foreach (var record in _bumpPrsToRecord.ToList())
        {
            try
            {
                using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{record.NodeId}/bump-pr", new StringContent(
                    JsonSerializer.Serialize(new { repo = record.Repo, number = record.Number, url = record.Url, by = input.AgentFlag }, Json),
                    System.Text.Encoding.UTF8, "application/json"));
                if (response.IsSuccessStatusCode) _bumpPrsToRecord.Remove(record);
                else sayOnce($"bump-record|{record.NodeId}|{(int)response.StatusCode}",
                    $"  ⚠ Stoat did not record {record.Repo}#{record.Number} on '{record.NodeId}' ({(int)response.StatusCode})");
            }
            catch (HttpRequestException e)
            {
                sayOnce($"bump-record|{record.NodeId}|{e.Message}", $"  ⚠ Stoat did not record {record.Repo}#{record.Number} on '{record.NodeId}': {e.Message}");
            }
        }
    }

    private void toRecord(string repository, IReadOnlyList<PinEdit> edits, int number, string url)
    {
        foreach (var nodeId in edits.Select(x => x.NodeId).Distinct(StringComparer.Ordinal))
        {
            _bumpPrsToRecord.RemoveAll(x => x.NodeId == nodeId);
            _bumpPrsToRecord.Add(new BumpPrToRecord(nodeId, repository, number, url));
        }
    }

    /// <summary>
    /// The pin-bump PR (stoat#226): real releases due on pins read from the default branch go into one PR for this repository, on a branch named
    /// for the plan, so a later poll updates it rather than opening another. The default branch is never pushed to; the branch is cut from it
    /// with plumbing, so no person's working copy moves. The PR, opened or found, is recorded on each consume node it carries.
    /// </summary>
    internal void BumpPinsByPr(string projectDir, RunPlanInput input, string repository, IReadOnlyList<PinEdit> edits)
    {
        var branch = PinBumpPrs.BranchFor(input.PlanSlug);
        var listed = gh("pr", "list", "--repo", repository, "--head", branch, "--state", "all", "--json", "number,state,title,url");
        if (listed.Exit != 0)
        {
            sayOnce($"bump-list|{listed.Error}", $"  ⚠ could not ask GitHub for {branch}'s PR: {listed.Error.Trim()}");
            return;
        }

        var prs = JsonSerializer.Deserialize<List<BranchPr>>(listed.Output, Json) ?? [];
        var action = PinBumpPrs.Decide(edits, prs);
        if (action.Kind == PinBumpKind.Leave)
        {
            sayOnce($"bump|{action.Why}", $"  ⧗ pin bump: {action.Why}");
            return;
        }

        // The open PR is what these pins ride from now on, whatever this look adds to it.
        if (action is { Kind: PinBumpKind.Update, Pr: { } open }) toRecord(repository, edits, open.Number, open.Url);

        var errors = new List<string>();
        if (action.Kind == PinBumpKind.Open)
        {
            // A fresh branch from the default branch: an earlier PR's merged or closed commits must not ride along.
            if (IntegrationBranch.FreshBase(projectDir, null, errors) is not { } @base)
            {
                foreach (var error in errors) sayOnce($"bump-base|{error}", $"  ⚠ pin bump: {error}");
                return;
            }

            if (PinCommits.CheckedOutIn(projectDir, branch) is { } worktree)
            {
                sayOnce($"bump-out|{worktree}", $"  ⚠ pin bump: '{branch}' is checked out in {worktree}, so it is not cut again from {@base}");
                return;
            }

            if (PinCommits.run(projectDir, ["branch", "--force", "--no-track", branch, @base]) is { Exit: not 0 } cut)
            {
                sayOnce($"bump-cut|{cut.Error}", $"  ⚠ pin bump: could not cut '{branch}' from {@base}: {cut.Error.Trim()}");
                return;
            }
        }
        else if (PinCommits.LocalBranch(projectDir, branch) is null)
        {
            sayOnce($"bump-gone|{branch}", $"  ⚠ pin bump: #{action.Pr!.Number} is open but '{branch}' is neither here nor on origin");
            return;
        }

        var files = manifestFiles(projectDir, branch, null).ToDictionary(x => x.Path, x => x.Text, StringComparer.Ordinal);
        foreach (var edit in edits.Where(x => x.Manifest is not null && !files.ContainsKey(x.Manifest!)))
        {
            if (PinCommits.ReadCommitted(projectDir, branch, edit.Manifest!) is { } text) files[edit.Manifest!] = text;
        }

        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var edit in edits)
        {
            var ordered = (edit.Manifest is { } manifest ? files.Where(x => x.Key == manifest) : PackagePins.ConfigPaths.Where(files.ContainsKey).Select(p => KeyValuePair.Create(p, files[p])))
                .Select(x => (x.Key, x.Value)).ToList();
            if (PinEdits.Apply(ordered, edit.Package, edit.Version) is not { } edited)
            {
                sayOnce($"nopin|{edit.NodeId}", $"  ⚠ '{edit.NodeId}': no manifest on the default branch pins {edit.Package}, so there is nothing to move");
                continue;
            }

            foreach (var (path, text) in edited.Where(x => files.GetValueOrDefault(x.Key) != x.Value))
            {
                files[path] = text;
                changed[path] = text;
            }
        }

        // Nothing to change is the moment after a merge, before the sweep observes the pins: never a PR with an empty diff.
        if (changed.Count == 0)
        {
            sayOnce($"bump-none|{branch}|{PinBumpPrs.TitleFor(edits)}", $"  ⧗ pin bump: {PinBumpPrs.TitleFor(edits)} is already on '{branch}'");
            if (action.Kind == PinBumpKind.Open) return;
        }
        else if (PinCommits.Commit(projectDir, branch, changed, $"{PinBumpPrs.TitleFor(edits)} (stoat run-plan {input.PlanSlug})", errors) is null)
        {
            foreach (var error in errors) sayOnce($"bump-commit|{error}", $"  ⚠ pin bump: {error}");
            return;
        }

        if (action.Kind == PinBumpKind.Update)
        {
            if (changed.Count > 0 && PinCommits.Push(projectDir, branch, errors))
                System.Console.WriteLine($"  📌 pin bump: {PinBumpPrs.TitleFor(edits)} pushed to #{action.Pr!.Number} ({action.Pr.Url})");
            foreach (var error in errors) sayOnce($"bump-push|{error}", $"  ⚠ pin bump: {error}");
            return;
        }

        // A branch left on origin by an earlier, merged or closed PR is replaced: it is the runner's own, and no PR is open on it. Pruned first, so
        // the lease is against what origin has now, not a branch GitHub deleted at the merge.
        PinCommits.run(projectDir, ["fetch", "--quiet", "--prune", "origin"]);
        if (PinCommits.run(projectDir, ["push", "--force-with-lease", "origin", $"refs/heads/{branch}:refs/heads/{branch}"]) is { Exit: not 0 } pushed)
        {
            sayOnce($"bump-push|{pushed.Error}", $"  ⚠ pin bump: git push origin {branch} failed: {pushed.Error.Trim()}");
            return;
        }

        var defaultBranch = gh("repo", "view", repository, "--json", "defaultBranchRef", "--jq", ".defaultBranchRef.name").Output.Trim();
        var created = gh("pr", "create", "--repo", repository, "--head", branch, "--base", defaultBranch.Length > 0 ? defaultBranch : "main",
            "--title", PinBumpPrs.TitleFor(edits), "--body", PinBumpPrs.BodyFor(input.PlanSlug, edits));
        System.Console.WriteLine(created.Exit == 0
            ? $"  📌 pin bump: opened {created.Output.Trim()} — {PinBumpPrs.TitleFor(edits)}"
            : $"  ⚠ pin bump: could not open the PR for '{branch}': {created.Error.Trim()}");
        if (created.Exit == 0 && PinBumpPrs.NumberOf(created.Output) is { } number) toRecord(repository, edits, number, created.Output.Trim());
    }

    /// <summary>Publish nodes whose repository has no recorded way of packing (stoat#217): an agent works it out, packs, and records it.</summary>
    private static IReadOnlyList<PackStep> packsByAgent(IReadOnlyList<RunnerNode> nodes, RunnerConfig config, IReadOnlySet<string> busy,
        IReadOnlyDictionary<string, int> attempts, IReadOnlyDictionary<string, string> repoBranches, string? integration)
        => PackageTrain.Decide(nodes, config, busy, attempts, repoBranches, integration).PackByAgent;

    private void startPack(string projectDir, RunPlanInput input, PackStep step)
    {
        var worktree = Path.Combine(Path.GetDirectoryName(projectDir)!, $"{Path.GetFileName(projectDir)}-pack-{step.NodeId}");
        if (Directory.Exists(worktree)) git(projectDir, $"worktree remove --force \"{worktree}\"");

        if (startPointFor(projectDir, step.Branch) is not { } start)
        {
            sayOnce($"pack-base|{step.NodeId}", $"  ⚠ cannot pack '{step.NodeId}': no branch to pack from (no '{step.Branch ?? "default"}' here or on origin)");
            return;
        }

        if (!git(projectDir, $"worktree add --detach \"{worktree}\" {start}")) return;

        var command = new RepositoryPack(step.Recipe!, step.Cwd, [], "", default).Render(step.Version, step.Folder);
        var directory = step.Cwd is null ? worktree : Path.Combine(worktree, step.Cwd);
        var log = Path.Combine(Path.GetDirectoryName(projectDir)!, $"stoat-pack-{step.NodeId}.log");

        var info = new ProcessStartInfo("/bin/sh") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(command);
        info.Environment.Remove("CLAUDE_CODE_SESSION_ID");

        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            System.Console.Error.WriteLine($"  could not start the pack of '{step.NodeId}': {e.Message}");
            process = null;
        }

        if (process is null)
        {
            git(projectDir, $"worktree remove --force \"{worktree}\"");
            return;
        }

        pipe(process, log, reportsResult: false);
        _packAttempts[step.NodeId] = _packAttempts.GetValueOrDefault(step.NodeId) + 1;
        _packs[step.NodeId] = new RunningPack(step, process, worktree, log, DateTimeOffset.UtcNow);
        System.Console.WriteLine($"  📦 packing {step.Package} {step.Version} for '{step.NodeId}' from {start} ({WorktreeStart.ShortSha(projectDir, start)}) (attempt {_packAttempts[step.NodeId]}): {command} · log: {log}");
    }

    private void reapPacks(IReadOnlyList<RunnerNode> nodes)
    {
        foreach (var (nodeId, pack) in _packs.ToList())
        {
            var limit = pack.Step.Timeout ?? TimeSpan.FromMinutes(60);
            if (!pack.Process.HasExited && DateTimeOffset.UtcNow - pack.Started > limit)
            {
                try { pack.Process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                System.Console.WriteLine($"  ✗ the pack of '{nodeId}' ran past {Gates.Durations.Format(limit)} and was stopped");
            }

            if (!pack.Process.HasExited) continue;
            _packs.Remove(nodeId);

            // Done is the package on the feed, never the exit code (stoat#217): a script that exits 0 having written nothing packed nothing.
            var landed = Directory.Exists(pack.Step.Folder)
                         && Directory.EnumerateFiles(pack.Step.Folder, "*.nupkg").Any(x =>
                             string.Equals(Path.GetFileName(x), $"{pack.Step.Package}.{pack.Step.Version}.nupkg", StringComparison.OrdinalIgnoreCase));
            var exit = pack.Process.ExitCode;
            pack.Process.Dispose();
            var root = Path.GetDirectoryName(pack.Worktree)!;
            git(root, $"worktree remove --force \"{pack.Worktree}\"");

            System.Console.WriteLine(landed
                ? $"  ✓ packed {pack.Step.Package} {pack.Step.Version} to {pack.Step.Folder} for '{nodeId}' (exit {exit}) — the feed will say it is done"
                : $"  ✗ the pack of '{nodeId}' exited {exit} and wrote no {pack.Step.Package}.{pack.Step.Version}.nupkg to {pack.Step.Folder} — see {pack.Log}");
        }
    }

    /// <summary>
    /// The pins this runner's repository has COMMITTED on each consume node's branch (stoat#219), reported to Stoat so a local pin it never
    /// pushes still decides the node. A branch that exists only on origin is GitHub's to report.
    /// </summary>
    private static IReadOnlyList<LocalPin> readLocalPins(string projectDir, IReadOnlyList<RunnerNode> nodes, RunnerConfig config)
    {
        var pins = new List<LocalPin>();
        foreach (var node in nodes.Where(x => x is { Kind: "consume", Pin.Branch: not null }
                                              && string.Equals(x.Repo, config.ProjectRepository, StringComparison.OrdinalIgnoreCase)))
        {
            var branch = node.Pin!.Branch!;
            if (PinCommits.run(projectDir, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"]).Exit != 0) continue;

            var files = manifestFiles(projectDir, branch, node.Pin.Manifest);
            var (version, source) = node.Pin.Manifest is { } manifest
                ? PackagePins.FindPinIn(files, manifest, node.Pin.Package)
                : PackagePins.FindPin(files, node.Pin.Package);
            pins.Add(new LocalPin(node.Repo!, node.Pin.Package, branch, version, source, projectDir));
        }

        return pins;
    }

    /// <summary>The manifest files as the branch has them committed: the node's own, else Central Package Management's.</summary>
    private static IReadOnlyList<(string Path, string Text)> manifestFiles(string projectDir, string branch, string? manifest)
        => (manifest is null ? PackagePins.ConfigPaths : [.. PackagePins.ConfigPaths, manifest])
            .Distinct(StringComparer.Ordinal)
            .Select(path => (Path: path, Text: PinCommits.ReadCommitted(projectDir, branch, path)))
            .Where(x => x.Text is not null)
            .Select(x => (x.Path, x.Text!))
            .ToList();

    /// <summary>
    /// Move a branch's pins, committed together (stoat#218), and for the replay push the branch once no manifest it reads carries a local pack
    /// (stoat#220). Each problem is said once, and the step is tried again every poll: a person fixing the config, or a branch that moved, needs no restart.
    /// </summary>
    private void movePins(string projectDir, RunPlanInput input, IReadOnlyList<RunnerNode> nodes, PinStep step, bool replay)
    {
        var errors = new List<string>();
        if (PinCommits.LocalBranch(projectDir, step.Branch) is null)
        {
            sayOnce($"branch|{step.Branch}", $"  ⚠ no branch '{step.Branch}' in {projectDir} or on origin: its pins cannot move");
            return;
        }

        if (step.Edits.Count > 0)
        {
            var files = manifestFiles(projectDir, step.Branch, null).ToDictionary(x => x.Path, x => x.Text, StringComparer.Ordinal);
            foreach (var edit in step.Edits.Where(x => x.Manifest is not null && !files.ContainsKey(x.Manifest!)))
            {
                if (PinCommits.ReadCommitted(projectDir, step.Branch, edit.Manifest!) is { } text) files[edit.Manifest!] = text;
            }

            var changed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var edit in step.Edits)
            {
                if (!replay && whyNotRestorable(projectDir, nodes, edit) is { } why)
                {
                    sayOnce($"restore|{edit.NodeId}|{edit.Version}", $"  ⚠ not moving '{edit.NodeId}' to {edit.Version}: {why}");
                    continue;
                }

                var ordered = (edit.Manifest is { } manifest ? files.Where(x => x.Key == manifest) : PackagePins.ConfigPaths.Where(files.ContainsKey).Select(p => KeyValuePair.Create(p, files[p])))
                    .Select(x => (x.Key, x.Value)).ToList();
                if (PinEdits.Apply(ordered, edit.Package, edit.Version) is not { } edited)
                {
                    sayOnce($"nopin|{edit.NodeId}", $"  ⚠ '{edit.NodeId}': no manifest on '{step.Branch}' pins {edit.Package}, so there is nothing to move");
                    continue;
                }

                foreach (var (path, text) in edited)
                {
                    files[path] = text;
                    changed[path] = text;
                }
            }

            if (changed.Count > 0)
            {
                var what = string.Join(", ", step.Edits.Select(x => $"{x.Package} {x.Version}"));
                var message = replay
                    ? $"Pin {what}, the published releases (stoat run-plan {input.PlanSlug}: replay)"
                    : $"Pin {what} from the local feed (stoat run-plan {input.PlanSlug})";
                if (PinCommits.Commit(projectDir, step.Branch, changed, message, errors) is { } sha)
                    System.Console.WriteLine($"  📌 {(replay ? "replayed" : "pinned")} {what} on '{step.Branch}' ({sha[..Math.Min(10, sha.Length)]}){(replay ? "" : " — committed here, never pushed")}");
                else foreach (var error in errors) sayOnce($"commit|{step.Branch}|{error}", $"  ⚠ {error}");
            }
        }

        if (!replay) return;

        // Never a push with a local pack left anywhere a manifest pins one (stoat#220), whichever node it belongs to.
        var left = manifestFiles(projectDir, step.Branch, null)
            .Concat(nodes.Where(x => x.Pin is { Manifest: not null } && x.Pin.Branch == step.Branch)
                .Select(x => (Path: x.Pin!.Manifest!, Text: PinCommits.ReadCommitted(projectDir, step.Branch, x.Pin.Manifest!) ?? "")))
            .SelectMany(x => PinEdits.LocalVersionsIn(x.Text).Select(v => $"{v} in {x.Path}"))
            .Distinct()
            .ToList();
        if (left.Count > 0)
        {
            sayOnce($"left|{step.Branch}|{string.Join(",", left)}", $"  ⚠ not pushing '{step.Branch}': it still pins local packs ({string.Join("; ", left)})");
            return;
        }

        if (PinCommits.Ahead(projectDir, step.Branch) is not > 0) return;

        errors.Clear();
        if (PinCommits.Push(projectDir, step.Branch, errors))
            System.Console.WriteLine($"  ⇪ pushed '{step.Branch}': every pin on it is a published release");
        else foreach (var error in errors) sayOnce($"push|{step.Branch}|{error}", $"  ⚠ {error}");
    }

    /// <summary>Whether a restore in this checkout could get the version (stoat#218): on a folder feed, and that feed visible to NuGet here.</summary>
    private static string? whyNotRestorable(string projectDir, IReadOnlyList<RunnerNode> nodes, PinEdit edit)
    {
        if (!LocalPacks.IsLocal(edit.Version)) return null;

        var folder = nodes.Select(x => x.Pack?.Folder).OfType<string>().Distinct()
            .FirstOrDefault(f => Directory.Exists(f) && File.Exists(Path.Combine(f, $"{edit.Package}.{edit.Version}.nupkg"))
                                 || Directory.Exists(f) && Directory.EnumerateFiles(f, "*.nupkg").Any(x =>
                                     string.Equals(Path.GetFileName(x), $"{edit.Package}.{edit.Version}.nupkg", StringComparison.OrdinalIgnoreCase)));
        if (folder is null) return $"no folder feed here has {edit.Package}.{edit.Version}.nupkg";

        var user = NuGetSources.UserConfigPath();
        var root = GitRemotes.FindRoot(projectDir) ?? projectDir;
        var repository = NuGetSources.RepositoryConfig(root);
        return NuGetSources.WhyNot(File.Exists(user) ? File.ReadAllText(user) : null, Path.GetDirectoryName(user)!,
            repository is null ? null : File.ReadAllText(repository), root, folder, edit.Package);
    }

    /// <summary>The ref a pack or a packing agent starts from (stoat#255): the freshest copy of the branch, the local one only when it
    /// has commits origin lacks; with no branch, or none found, the remote default branch. Never HEAD; null when there is none.</summary>
    private static string? startPointFor(string projectDir, string? branch)
        => WorktreeStart.For(projectDir, "publish", null, branch, null, []);

    private void sayOnce(string key, string line)
    {
        if (_trainSaid.Add(key)) System.Console.WriteLine(line);
    }

    /// <summary>
    /// A packing agent's prompt (stoat#217): pack this one version to this feed, record how, change nothing. The repository has no recorded way
    /// of packing, which is the only reason an agent is here: the next pack is the runner's own.
    /// </summary>
    internal static string packPrompt(string plan, SpawnAgent spawn, RunnerNode node, string worktree, string? repository, string? brief = null)
    {
        var view = node.Pack!;
        return $"""
            You are packing one NuGet package to a local folder feed for coordination plan '{plan}'.
            The Stoat node '{spawn.NodeId}' is ALREADY CLAIMED for you: work only this node.{Brief(brief)}
            Pack {node.Package} at exactly version {view.Next} into the folder {view.Folder}, from this directory: {worktree}.
            Done means exactly this: the file {node.Package}.{view.Next}.nupkg is in {view.Folder}. Stoat watches the folder; your word moves nothing.
            First find how this repository packs: its own build script (a Nuke or Cake build with a Pack target, build.sh or build.ps1, a pack
            script) before a bare `dotnet pack -c Release -p:Version={view.Next} -o {view.Folder}`. A script usually packs every package the
            repository publishes; that is fine.
            Once it has worked, record how with the declare_repository_pack tool (slug {repository ?? "this repository"}): the command with
            {RepositoryPack.VersionToken} where the version goes and {RepositoryPack.FeedToken} where the folder goes, and cwd if it is not the root. That is what
            lets the runner pack this repository by itself next time.
            Do NOT commit, push, publish to nuget.org or any other remote feed, or change any pinned version.
            {SharedMachineFence}
            """;
    }
}
