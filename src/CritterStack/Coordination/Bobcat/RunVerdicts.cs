namespace CritterStack.Coordination.Bobcat;

/// <summary>
/// One word for a Bobcat run wherever critterstack shows one: <c>running</c>, <c>passed</c>, <c>failed</c>, <c>orphaned</c> or
/// <c>empty</c>. A finished run that ran no tests is <c>empty</c> (amber, "no tests ran"), never <c>passed</c>, whatever its exit
/// code says (bobcat#906): green on a run that proved nothing looks like proof and is not. The rule is the run console's own
/// (Bobcat.Ui's <c>ranNothing</c>): finished, not orphaned, its counts known, and nothing passed, failed, passed on retry or came
/// out indeterminate. Skipped tests are not tests that ran. A run that ran nothing and exited non-zero is <c>failed</c>: something
/// broke before any test, which red says better.
/// </summary>
/// <remarks>Description only: a gate's verdict is <see cref="Gates.GateEvidence"/>'s, and this decides nothing.</remarks>
public static class RunVerdicts
{
    public const string Running = "running";
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string Orphaned = "orphaned";
    public const string Empty = "empty";

    /// <summary>What a page says for <see cref="Empty"/>.</summary>
    public const string NothingRan = "no tests ran";

    public static bool RanNothing(bool finished, bool orphaned, int? passed, int? failed, int? passedOnRetry, int? indeterminate)
        => finished && !orphaned && passed is { } p && p + (failed ?? 0) + (passedOnRetry ?? 0) + (indeterminate ?? 0) == 0;

    public static bool RanNothing(BobcatRun run)
        => RanNothing(run.Finished, run.Orphaned, run.Passed, run.Failed, run.PassedOnRetry, run.Indeterminate);

    public static string Of(bool finished, bool orphaned, int? exitCode, bool ranNothing)
        => orphaned ? Orphaned : !finished ? Running : exitCode != 0 ? Failed : ranNothing ? Empty : Passed;

    public static string Of(BobcatRun run) => Of(run.Finished, run.Orphaned, run.ExitCode, RanNothing(run));
}
