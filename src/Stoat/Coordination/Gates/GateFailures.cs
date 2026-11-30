using System.Collections.Concurrent;
using Bobcat.Ui.Runs;
using Stoat.Coordination.Runs;

namespace Stoat.Coordination.Gates;

/// <summary>
/// What kind of failure a red gate step is (design #248 case 2.1). ⚠️ <b>Description only</b>: nothing reads a kind to
/// decide a step, a gate or readiness. The state still comes from the exit code and the Bobcat verdicts, exactly as
/// before; this only says which sort of red it is, so a card can say <c>build ✕</c> or <c>tests ✕ 12</c> without opening a log.
/// </summary>
public static class GateFailureKinds
{
    /// <summary>It exited non-zero and no test result arrived inside its window (no Bobcat run or unit started during the exec
    /// run), or its output ends on an MSBuild, NuGet, SDK or compiler error.</summary>
    public const string Build = "build";

    /// <summary>A run or unit reported failed scenarios, or the output's test summary says tests failed.</summary>
    public const string Tests = "tests";

    /// <summary>Killed at its declared timeout.</summary>
    public const string Timeout = "timeout";

    /// <summary>It passed, under another command than the step declares.</summary>
    public const string Mismatch = "mismatch";

    /// <summary>It started and never finished: its process is gone, or its Bobcat publisher stopped without finishing.</summary>
    public const string Abandoned = "abandoned";
}

/// <summary>One failing test as a card and the zoom name it: its spec identity, or the test's display name for a test
/// only a supervisor forwarded, with the first line of its message. Read from the run receiver's memory per load, never stored.</summary>
/// <param name="Name">The spec identity <c>{Feature}/{Scenario}</c> (a data-driven spec's method identity once for all its rows), or
/// the framework's display name for a plain test.</param>
/// <param name="Message">The first line of why it failed; null when the run carried none (a supervised suite's forwarded test has no
/// field for it until JasperFx/bobcat#825), which the page shows as the name alone.</param>
/// <param name="RunId">The run it failed in, so the zoom can link the <c>failing_spec</c> read of it.</param>
/// <param name="Uid">The uid <c>failing_spec</c> takes for it.</param>
public record FailingTestView(string Name, string? Message, Guid RunId, string Uid);

/// <summary>A red step's (or a gate with no steps') kind of failure, how many tests failed, and which.</summary>
public record GateFailure(string Kind, int? FailedTests = null, IReadOnlyList<FailingTestView>? Failing = null);

public static class GateFailures
{
    /// <summary>How many failing tests a card carries; the zoom lists them all.</summary>
    public const int OnCard = 5;

    /// <summary>
    /// The kind of a red step, pure. <paramref name="state"/> is the step's own state (<c>failed</c>, <c>mismatch</c>, <c>abandoned</c>;
    /// anything else has no failure). <paramref name="exec"/> is the <c>critterstack gate exec</c> run that is this attempt, or wraps it;
    /// <paramref name="runs"/> are the Bobcat runs that are this attempt (or started inside the exec run's window).
    /// </summary>
    /// <remarks>
    /// Failed scenarios come first: a run that said which tests failed is the best evidence there is, and a test task that fails
    /// often ends its output on an MSBuild error wrapping the failure. Then the output: a compiler, MSBuild, NuGet or SDK error is a
    /// build; a test summary saying tests failed is tests (a suite that reports to no Bobcat monitor). Then the window: an exec run
    /// that exited non-zero with no Bobcat run started inside it ran no test that anyone heard of, which is the build that died first.
    /// </remarks>
    public static GateFailure? Classify(string state, GateRun? exec, IReadOnlyList<Bobcat.BobcatRun> runs, FailingTestCache? memory)
    {
        if (state == "mismatch") return new GateFailure(GateFailureKinds.Mismatch);
        if (state == "abandoned") return new GateFailure(GateFailureKinds.Abandoned);
        if (state != "failed") return null;
        if (exec is { TimedOut: true }) return new GateFailure(GateFailureKinds.Timeout);

        var red = runs.Where(x => x.Orphaned || x is { Finished: true, ExitCode: not 0 }).ToList();
        var listed = memory?.For(red.Select(x => x.RunId));
        var counted = red.Sum(x => x.Failed ?? 0);
        var failed = counted > 0 ? counted : memory?.Count(red.Select(x => x.RunId)) ?? 0;
        if (failed > 0) return new GateFailure(GateFailureKinds.Tests, failed, listed);

        if (GateOutput.BuildError(exec?.OutputTail)) return new GateFailure(GateFailureKinds.Build);
        if (GateOutput.TestsFailed(exec?.OutputTail, out var summarised)) return new GateFailure(GateFailureKinds.Tests, summarised);
        if (exec is { Finished: true, ExitCode: not 0 } && runs.Count == 0) return new GateFailure(GateFailureKinds.Build);
        if (red.Any(x => x.Orphaned)) return new GateFailure(GateFailureKinds.Abandoned);

        // A Bobcat run that exited red with no failed scenario, under a green or no exec run: something failed, and nothing says what.
        return null;
    }

    /// <summary>
    /// A run's failing tests as the card names them, from the run console's memory: one entry per specification (a
    /// data-driven spec's rows under its method's identity, as <c>failing_tests</c> lists them), in identity order.
    /// </summary>
    /// <param name="rows">Which scenarios are rows of which method (<see cref="RunRows"/>); absent, none are.</param>
    public static IReadOnlyList<FailingTestView> From(RunProjection run, RunRows? rows = null)
        => SpecOutcomes.Group(run.Scenarios, s => rows?.ParentOf(run.RunId, s.Uid))
            .Where(g => g.HasRows ? g.Rows.Any(r => SpecOutcomes.IsFailure(r.Outcome)) : SpecOutcomes.IsFailure(g.Self?.Outcome))
            .Select(g =>
            {
                var scenario = g.HasRows ? g.Rows.First(r => SpecOutcomes.IsFailure(r.Outcome)) : g.Self!;
                // A test only the supervisor forwarded carries the worker's test id as its uid; its name is the display name.
                var name = !g.HasRows && scenario.State is not null && scenario.Scenario is { Length: > 0 } display ? display : g.Identity;
                return new FailingTestView(name, FirstLine(scenario.ErrorMessage ?? scenario.Steps.FirstOrDefault(x => x.ErrorMessage is { Length: > 0 })?.ErrorMessage),
                    run.RunId, g.Identity);
            })
            .ToList();

    /// <summary>The first line of a message with something on it, bounded; null when there is none.</summary>
    public static string? FirstLine(string? message)
    {
        var line = message?.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0);
        return line is null ? null : line.Length <= 200 ? line : line[..199] + "…";
    }
}

/// <summary>
/// The failing tests of the runs the run receiver holds, by run id: read from its memory when the snapshot is
/// loaded, the way <see cref="LiveRunCache"/> reads progress, and NEVER stored. A run is read only when a red gate asks for it,
/// once per load. Empty with no run console in this process.
/// </summary>
public sealed class FailingTestCache
{
    private readonly Func<Guid, IReadOnlyList<FailingTestView>?> _lookup;
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<FailingTestView>> _read;

    /// <param name="limit">How many a list carries: <see cref="GateFailures.OnCard"/> for a card, null for the zoom's whole list.</param>
    public FailingTestCache(IEnumerable<IReadOnlyList<FailingTestView>>? runs = null, int? limit = GateFailures.OnCard)
        : this(null, limit, new ConcurrentDictionary<Guid, IReadOnlyList<FailingTestView>>(
            (runs ?? []).Where(x => x.Count > 0).Select(x => KeyValuePair.Create(x[0].RunId, x))))
    {
    }

    /// <param name="lookup">Reads one run's failing tests from the receiver's memory; null when it does not hold the run.</param>
    public FailingTestCache(Func<Guid, IReadOnlyList<FailingTestView>?> lookup, int? limit = GateFailures.OnCard)
        : this(lookup, limit, new ConcurrentDictionary<Guid, IReadOnlyList<FailingTestView>>())
    {
    }

    private FailingTestCache(Func<Guid, IReadOnlyList<FailingTestView>?>? lookup, int? limit, ConcurrentDictionary<Guid, IReadOnlyList<FailingTestView>> read)
    {
        _lookup = lookup ?? (_ => null);
        _read = read;
        Limit = limit;
    }

    /// <summary>How many tests a list carries; null for all of them.</summary>
    public int? Limit { get; }

    /// <summary>The same memory, every failing test listed: the zoom's read. Shares what this load has read already.</summary>
    public FailingTestCache Unbounded() => new(_lookup, null, _read);

    /// <summary>The failing tests of these runs in order, at most <see cref="Limit"/>; null when memory names none.</summary>
    public IReadOnlyList<FailingTestView>? For(IEnumerable<Guid> runIds)
    {
        var all = runIds.SelectMany(read).ToList();
        if (all.Count == 0) return null;
        return Limit is { } limit && all.Count > limit ? all.Take(limit).ToList() : all;
    }

    /// <summary>How many failing tests memory names for these runs, uncapped.</summary>
    public int Count(IEnumerable<Guid> runIds) => runIds.Sum(x => read(x).Count);

    private IReadOnlyList<FailingTestView> read(Guid runId) => _read.GetOrAdd(runId, id => _lookup(id) ?? []);
}
