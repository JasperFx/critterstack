namespace CritterStack.Coordination.Bobcat;

/// <summary>
/// The board's runs and their spec evidence, folded run by run and kept between sweeps (critterstack#21, fix 2), so a sweep
/// re-reads and re-folds only the runs that changed instead of every run on the board.
/// </summary>
/// <remarks>
/// <para>
/// What it gives back is exactly what a full rebuild gives, <see cref="BobcatPoller.Evidence"/> over the whole board: every
/// run's finished Bobcat scenarios folded to the latest verdict per spec identity and run tag, a forwarded plain test left out
/// (critterstack#18), a theory row kept as its own verdict naming its method (folded under <c>ParentSpecId</c> by whoever reads
/// it). <c>RunBoardFoldTests</c> pin that a sequence of incremental sweeps equals the full rebuild over the same board.
/// </para>
/// <para>
/// Held per run: its summary and the best candidate it offers for each (identity, tag). Held per (identity, tag): the
/// candidates every run offers and the winner, which is the latest, and on a tie the greater run id, the same rule as
/// <see cref="BobcatPoller.Evidence"/> (<see cref="Beats"/>), so the answer never depends on the order the board lists its runs.
/// Re-folding a run touches only its own (identity, tag) keys.
/// </para>
/// <para>
/// A run the board no longer lists is dropped with its candidates whatever took it off (the per-suite cap, an eject by hand, the
/// archive's age sweep), since <see cref="Apply"/> is handed the board's ids every time: those removals raise no event.
/// Not thread-safe: <see cref="BobcatPoller"/> sweeps one at a time.
/// </para>
/// </remarks>
public sealed class RunBoardFold
{
    private readonly Dictionary<Guid, foldedRun> _runs = new();
    private readonly Dictionary<EvidenceKey, List<Candidate>> _candidates = new();
    private readonly SortedDictionary<EvidenceKey, SpecVerdict> _winners = new(EvidenceKey.Order);
    private List<Guid> _order = [];

    /// <summary>Whether a full board has been folded since this was made or <see cref="Reset"/>: an incremental sweep needs one.</summary>
    public bool Primed { get; private set; }

    /// <summary>Whether this run is held.</summary>
    public bool Holds(Guid runId) => _runs.ContainsKey(runId);

    /// <summary>Forget everything: the next sweep must read the whole board.</summary>
    public void Reset()
    {
        _runs.Clear();
        _candidates.Clear();
        _winners.Clear();
        _order = [];
        Primed = false;
    }

    /// <summary>Fold the whole board afresh.</summary>
    public void Replace(IReadOnlyList<BobcatBoardRun> board)
    {
        Reset();
        Apply(board.Select(x => x.Run.RunId).ToList(), board);
    }

    /// <summary>
    /// Bring the fold level with the board: drop every held run <paramref name="board"/> does not list, and re-fold each run in
    /// <paramref name="read"/>, which must hold every listed run this does not hold yet.
    /// </summary>
    /// <param name="board">Every run on the board, in the board's order (the order <see cref="Runs"/> gives them back).</param>
    /// <param name="read">The runs read again, each with its finished scenarios. A run not on the board is ignored.</param>
    public void Apply(IReadOnlyList<Guid> board, IReadOnlyList<BobcatBoardRun> read)
    {
        var dirty = new HashSet<EvidenceKey>();
        var listed = board.ToHashSet();

        foreach (var gone in _runs.Keys.Where(x => !listed.Contains(x)).ToList()) remove(gone, dirty);

        foreach (var run in read)
        {
            if (!listed.Contains(run.Run.RunId)) continue;
            remove(run.Run.RunId, dirty);
            add(run, dirty);
        }

        foreach (var key in dirty) elect(key);

        _order = board.Where(_runs.ContainsKey).Distinct().ToList();
        Primed = true;
    }

    /// <summary>Every run held, in the board's order.</summary>
    public IReadOnlyList<BobcatRun> Runs() => _order.Select(x => _runs[x].Run).ToList();

    /// <summary>The evidence: the winning verdict per identity and tag, ordered by identity then tag (ordinal).</summary>
    public SpecEvidenceObservation Evidence(DateTimeOffset observedAt) => new(_winners.Values.ToList(), null, observedAt);

    /// <summary>
    /// Whether a verdict seen at <paramref name="at"/> in <paramref name="run"/> replaces the one held: it is later, or as late
    /// and from a greater run id. Never from the same run, so within a run the first of equally late scenarios stands.
    /// </summary>
    public static bool Beats(DateTimeOffset at, Guid run, DateTimeOffset heldAt, Guid heldRun)
        => at > heldAt || (at == heldAt && run.CompareTo(heldRun) > 0);

    /// <summary>When a scenario's verdict counts as seen: when it finished, else when its run started.</summary>
    public static DateTimeOffset SeenAt(BobcatScenario scenario, BobcatRun run)
        => scenario.FinishedAt ?? run.StartedAt ?? DateTimeOffset.MinValue;

    /// <summary>Whether a finished scenario is spec evidence: a forwarded plain test never is (critterstack#18).</summary>
    public static bool IsEvidence(BobcatScenario scenario) => scenario.Outcome is not null && !scenario.Forwarded;

    private void add(BobcatBoardRun boardRun, HashSet<EvidenceKey> dirty)
    {
        var (run, scenarios) = boardRun;
        var best = new Dictionary<EvidenceKey, Candidate>();
        foreach (var scenario in scenarios)
        {
            if (!IsEvidence(scenario)) continue;

            var key = new EvidenceKey(scenario.Uid, run.Tag);
            var at = SeenAt(scenario, run);
            if (best.TryGetValue(key, out var held) && !Beats(at, run.RunId, held.At, held.Verdict.RunId)) continue;

            best[key] = new Candidate(
                new SpecVerdict(scenario.Uid, scenario.Outcome!, run.RunId, scenario.FinishedAt, run.Tag, scenario.ParentSpecId), at);
        }

        foreach (var (key, candidate) in best)
        {
            if (!_candidates.TryGetValue(key, out var list)) _candidates[key] = list = [];
            list.Add(candidate);
            dirty.Add(key);
        }

        _runs[run.RunId] = new foldedRun(run, best.Keys.ToArray());
    }

    private void remove(Guid runId, HashSet<EvidenceKey> dirty)
    {
        if (!_runs.Remove(runId, out var held)) return;

        foreach (var key in held.Keys)
        {
            if (_candidates.TryGetValue(key, out var list))
            {
                list.RemoveAll(x => x.Verdict.RunId == runId);
                if (list.Count == 0) _candidates.Remove(key);
            }

            dirty.Add(key);
        }
    }

    private void elect(EvidenceKey key)
    {
        if (!_candidates.TryGetValue(key, out var list))
        {
            _winners.Remove(key);
            return;
        }

        var winner = list[0];
        for (var i = 1; i < list.Count; i++)
        {
            if (Beats(list[i].At, list[i].Verdict.RunId, winner.At, winner.Verdict.RunId)) winner = list[i];
        }

        _winners[key] = winner.Verdict;
    }

    private sealed record foldedRun(BobcatRun Run, EvidenceKey[] Keys);

    private readonly record struct Candidate(SpecVerdict Verdict, DateTimeOffset At);

    private readonly record struct EvidenceKey(string Identity, string? Tag)
    {
        // The order BobcatPoller.Evidence sorts its verdicts in: identity, then tag, ordinal, a null tag first.
        public static readonly IComparer<EvidenceKey> Order = Comparer<EvidenceKey>.Create((x, y) =>
        {
            var byIdentity = StringComparer.Ordinal.Compare(x.Identity, y.Identity);
            return byIdentity != 0 ? byIdentity : StringComparer.Ordinal.Compare(x.Tag, y.Tag);
        });
    }
}
