namespace Stoat.Coordination.Runners;

/// <summary>What <c>stoat runner</c> does next — the effects of one decision, carried out in order.</summary>
public abstract record SupervisorEffect
{
    /// <summary>Tell Stoat how the runner stands, on its behalf (<c>stoat.runner.status</c>).</summary>
    public sealed record Report(string State, string? Detail) : SupervisorEffect;

    /// <summary>Stop the running runner and wait for it to be gone — its files are locked until then.</summary>
    public sealed record Kill : SupervisorEffect;

    public sealed record Build : SupervisorEffect;

    public sealed record Launch : SupervisorEffect;
}

/// <summary>
/// The decisions of <c>stoat runner</c> (stoat#85), pure so each rule has a test: when to build,
/// launch, kill and report. The command around it only runs processes and watches files.
/// </summary>
/// <remarks>
/// <para>
/// <b>It owns the loop instead of driving <c>dotnet watch</c></b>, which is what #85 left to settle.
/// Three reasons, each a thing <c>dotnet watch</c> could not be told: a build failure is KNOWN here,
/// because this ran the build, where reading it off <c>dotnet watch</c>'s console output is a contract
/// with an SDK's wording; a runner that exits with <see cref="RunnerWire.RestartExitCode"/> is
/// relaunched at once, where <c>dotnet watch</c> waits for a file to change; and every launch is a
/// fresh process from a finished build, so nothing is patched in place — the reason #79 ruled out hot
/// reload (Wolverine's and Marten's generated code going stale) holds by construction.
/// </para>
/// <para>
/// ⚠️ <b>A change during a build is never dropped.</b> It marks the build stale, and a stale build
/// that succeeds is built again rather than launched: launching it would run code older than what
/// is on disk, and green-on-stale-code is the one outcome this must never produce.
/// </para>
/// <para>
/// <b>An exit that was not asked for waits for a file change.</b> Relaunching a runner that crashed
/// would crash it again, in a loop; the fix is an edit, and an edit is what restarts it.
/// </para>
/// </remarks>
public sealed class RunnerSupervisor
{
    public enum Phase { Idle, Building, Running, Waiting }

    public Phase State { get; private set; } = Phase.Idle;

    /// <summary>A file changed while a build was in flight, so that build is already stale.</summary>
    public bool Stale { get; private set; }

    public IReadOnlyList<SupervisorEffect> Start()
    {
        State = Phase.Building;
        Stale = false;
        return [new SupervisorEffect.Report(RunnerWire.Rebuilding, null), new SupervisorEffect.Build()];
    }

    public IReadOnlyList<SupervisorEffect> FilesChanged()
    {
        switch (State)
        {
            case Phase.Building:
                Stale = true;
                return [];

            case Phase.Running:
                State = Phase.Building;
                return [new SupervisorEffect.Report(RunnerWire.Rebuilding, null), new SupervisorEffect.Kill(), new SupervisorEffect.Build()];

            case Phase.Waiting:
                State = Phase.Building;
                return [new SupervisorEffect.Report(RunnerWire.Rebuilding, null), new SupervisorEffect.Build()];

            default:
                return [];
        }
    }

    public IReadOnlyList<SupervisorEffect> BuildFinished(bool succeeded, string? detail)
    {
        if (State != Phase.Building) return [];

        if (Stale)
        {
            Stale = false;
            return [new SupervisorEffect.Build()];
        }

        if (!succeeded)
        {
            State = Phase.Waiting;
            return [new SupervisorEffect.Report(RunnerWire.BuildFailed, detail)];
        }

        State = Phase.Running;
        return [new SupervisorEffect.Launch()];
    }

    /// <summary>The runner process ended on its own — never called for an exit this caused by killing it.</summary>
    /// <param name="registered">Whether this launch registered with Stoat as a resident runner.</param>
    /// <remarks>
    /// <para>
    /// A restart exits 75 (Bobcat 0.30.0, bobcat#397), which always relaunches. Bobcat 0.29.0 exited
    /// <b>0</b> for a restart, the same as an orderly stop, so 0 relaunches too — but only when this
    /// launch registered: a host that never went resident (an older Bobcat, a suite with no resident
    /// mode) runs its whole suite and exits 0 as well, and relaunching THAT would run the suite in a
    /// loop for ever.
    /// </para>
    /// </remarks>
    public IReadOnlyList<SupervisorEffect> RunnerExited(int exitCode, bool registered)
    {
        if (State != Phase.Running) return [];

        if (exitCode == RunnerWire.RestartExitCode || (exitCode == 0 && registered)) return [new SupervisorEffect.Launch()];

        State = Phase.Waiting;
        return [new SupervisorEffect.Report(RunnerWire.Exited, exitCode == 0
            ? "exited without registering as a resident runner — is the project hosted by Bobcat.Mtp's BobcatTestApplication on Bobcat 0.29 or later? Waiting for a file change"
            : $"exited with code {exitCode} — waiting for a file change")];
    }
}
