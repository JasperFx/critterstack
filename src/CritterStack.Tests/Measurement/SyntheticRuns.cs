using Bobcat.Ui.Contracts;

namespace CritterStack.Tests.Measurement;

/// <summary>
/// The shape of the run history a busy box holds (critterstack#15), as the events a Bobcat publisher posts: a full gate is one
/// run per unit, <c>{project}.{framework}</c>, under the gate's tag. Most units are plain test projects (test_started /
/// test_finished, forwarded by the supervisor); about one in seven is a projected spec suite (scenarios with planned steps,
/// step results with cells and touched types). Deterministic for a seed, so a measurement can be repeated.
/// </summary>
public sealed class SyntheticRuns
{
    private static readonly string[] Frameworks = ["net10.0", "net11.0"];

    private static readonly (string Repository, string Prefix, int Projects)[] Repositories =
    [
        ("JasperFx/wolverine", "Wolverine", 16),
        ("JasperFx/marten", "Marten", 10),
        ("JasperFx/jasperfx", "JasperFx", 8),
        ("JasperFx/polecat", "Polecat", 6),
        ("JasperFx/weasel", "Weasel", 6),
        ("JasperFx/fisher", "Fisher", 5),
        ("JasperFx/bobcat", "Bobcat", 12),
        ("JasperFx/critterstack", "critterstack", 3),
    ];

    private static readonly string[] Areas =
        ["Http", "Persistence", "Messaging", "Sagas", "Projections", "Events", "Linq", "Schema", "Tenancy", "Codegen", "Transport", "Core"];

    public SyntheticRuns(int seed = 15) => _random = new Random(seed);

    private readonly Random _random;

    /// <summary>A unit of a full gate: one test project on one framework, with its size and whether it is a spec suite.</summary>
    public sealed record Unit(string Repository, string Checkout, string Project, string Framework, int Tests, bool Specs)
    {
        public string Suite => $"{Project}.{Framework}";
    }

    /// <summary>
    /// Every unit the gates of <see cref="Repositories"/> run: 66 projects on two frameworks. Test counts follow a long tail
    /// (most projects a few hundred tests, a few several thousand), scaled by <paramref name="scale"/>.
    /// </summary>
    public IReadOnlyList<Unit> Units(double scale = 1.0)
    {
        var units = new List<Unit>();
        foreach (var (repository, prefix, projects) in Repositories)
        {
            var checkout = $"/measure/code/{repository.Split('/')[1]}";
            for (var i = 0; i < projects; i++)
            {
                var project = $"{prefix}.{Areas[i % Areas.Length]}{(i >= Areas.Length ? i / Areas.Length + 1 : "")}.Tests";
                // A long tail: exp of a normal, median ~180, a few projects over 2,000.
                var tests = (int)Math.Clamp(Math.Exp(5.2 + 1.0 * gaussian()) * scale, 10, 6000 * scale);
                var specs = _random.NextDouble() < 0.15;
                foreach (var framework in Frameworks) units.Add(new Unit(repository, checkout, project, framework, tests, specs));
            }
        }

        return units;
    }

    private double gaussian()
    {
        var u1 = 1.0 - _random.NextDouble();
        var u2 = _random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    /// <summary>
    /// One run of a unit, as the publisher sends it: started, every test or scenario, progress every 50, a heartbeat every
    /// 200 events, finished. <paramref name="testsToRun"/> cuts a run short (the burst stops at its cap), and the finish then
    /// counts what ran.
    /// </summary>
    public IEnumerable<MonitorEvent> Run(Unit unit, Guid runId, string? tag, DateTimeOffset startedAt, double failureRate = 0.02,
        int? testsToRun = null, Func<DateTimeOffset>? clock = null)
    {
        var now = clock ?? (() => startedAt);
        var total = Math.Min(unit.Tests, testsToRun ?? unit.Tests);
        yield return new RunStarted(runId, unit.Suite, unit.Checkout, "main", unit.Specs ? "in-process" : "supervised", startedAt,
            unit.Tests, tag, Session: null);

        var passed = 0;
        var failed = 0;
        var events = 0;
        for (var i = 0; i < total; i++)
        {
            var fails = _random.NextDouble() < failureRate;
            var at = now();
            var feature = $"{unit.Project.Replace(".Tests", "")}.{Areas[i % Areas.Length]}Specs";
            var uid = unit.Specs ? $"{feature}/scenario {i:D4} does what it says" : $"{unit.Project}.{feature}.test_{i:D4}";
            var durationMs = (long)(5 + _random.Next(0, 400));

            if (unit.Specs)
            {
                foreach (var e in scenario(runId, uid, feature, i, at, fails, durationMs)) { events++; yield return e; }
            }
            else
            {
                yield return new TestStarted(runId, uid, uid, i % 8, at);
                yield return new TestFinished(runId, uid, uid, fails ? "Failed" : "Passed", durationMs, i % 8, at,
                    ErrorMessage: fails ? failure(i) : null, StackTrace: fails ? stack(unit.Project) : null);
                events += 2;
            }

            if (fails) failed++; else passed++;

            if ((i + 1) % 50 == 0)
            {
                events++;
                yield return new RunProgress(runId, (long)(at - startedAt).TotalMilliseconds, i + 1, unit.Tests, 8, uid, uid, durationMs,
                    400_000_000, at, passed, failed, 0, 8);
            }

            if (events >= 200)
            {
                events = 0;
                yield return new RunHeartbeat(runId, at);
            }
        }

        yield return new RunFinished(runId, failed > 0 ? 1 : 0, passed, failed, 0, 0, now(), Skipped: 0);
    }

    private IEnumerable<MonitorEvent> scenario(Guid runId, string uid, string feature, int i, DateTimeOffset at, bool fails, long durationMs)
    {
        PlannedStepInfo[] planned =
        [
            new("Given", "the events {0} in stream {1}", "CritterStackSpec.GivenEvents", null, 20 + i % 40),
            new("When", "the command {0} is received", "CoordinationSpec.WhenReceived", null, 24 + i % 40),
            new("Then", "the events {0} are appended", "CritterStackSpec.ThenEvents", null, 28 + i % 40),
            new("Then", "the read model {0} reads {1}", "CritterStackSpec.ThenReadModel", null, 31 + i % 40),
        ];

        yield return new ScenarioStarted(runId, uid, feature, uid[(feature.Length + 1)..], 1, at, planned.Length, PlannedSteps: planned);
        for (var s = 0; s < planned.Length; s++)
        {
            var stepId = $"{uid}#{s + 1}";
            var stepFails = fails && s == planned.Length - 1;
            yield return new StepStarted(runId, uid, stepId, planned[s].Keyword, planned[s].Template.Replace("{0}", $"Order{i}Placed").Replace("{1}", $"order-{i}"),
                s + 1, planned.Length, durationMs / 4 * s, PlannedStepNumber: s + 1);
            StepCell[] cells =
            [
                new("Id", stepFails ? "failed" : "passed", $"order-{i}", $"order-{i}", RowIndex: 0),
                new("Total", stepFails ? "failed" : "passed", "42.00", stepFails ? "41.00" : "42.00", RowIndex: 0),
            ];
            yield return new StepFinished(runId, uid, stepId, stepFails ? "failed" : "passed", durationMs / 4, stepFails ? failure(i) : null,
                durationMs / 4 * (s + 1), cells, ["Id", "Total"]);
        }

        TouchedType[] touched =
        [
            new($"Order{i % 20}", $"Shop.Orders.Order{i % 20}", "Shop"),
            new($"PlaceOrder{i % 20}", $"Shop.Orders.PlaceOrder{i % 20}", "Shop"),
            new($"OrderPlaced{i % 20}", $"Shop.Orders.OrderPlaced{i % 20}", "Shop"),
        ];
        yield return new ScenarioFinished(runId, uid, fails ? "Failed" : "CleanPass", 1, durationMs, fails ? failure(i) : null, touched, at,
            StepsMs: durationMs - 2);
    }

    private static string failure(int i)
        => $"Shouldly.ShouldAssertException: order-{i}.Total\n    should be\n42.00m\n    but was\n41.00m\n\nAdditional Info:\n    The discount for tier Gold was applied twice when the cart held more than one line of the same product.";

    private static string stack(string project)
        => string.Join("\n", Enumerable.Range(0, 12).Select(n =>
            $"   at {project.Replace(".Tests", "")}.Internal.Frame{n}.InvokeAsync(MessageContext context, CancellationToken token) in /measure/code/src/{project}/Frame{n}.cs:line {40 + n}"));
}
