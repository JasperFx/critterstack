namespace CritterStack.Coordination.Bobcat;

/// <summary>
/// The latest completed verdict for one specification identity, folded across every run the
/// Bobcat viewer knows about. <see cref="Identity"/> is <c>{Feature}/{Scenario}</c> — the same
/// string a Bobcat scenario's <c>Uid</c> carries and a design-time
/// <c>SpecificationDescriptor.Identity</c> holds, which is what lets a slice node's gate join
/// run evidence with no mapping table and no reference to Bobcat.
/// </summary>
/// <param name="Tag">
/// The run's <c>BOBCAT_RUN_TAG</c>, when it had one. A run tagged
/// <c>{plan}/{nodeId}</c> is what lets a slice ignore verdicts produced by a DIFFERENT
/// slice's agent — see <see cref="SpecEvidenceCache.VerdictFor"/>. Null for any run nobody tagged,
/// which is the ordinary case and keeps its old meaning: evidence about everything.
/// </param>
/// <param name="Parent">
/// The method's identity when this verdict is one ROW of a data-driven specification (bobcat#569),
/// from the scenario's <c>ParentSpecId</c>; null otherwise. A slice binds the method, so
/// <see cref="SpecEvidenceCache.VerdictFor"/> folds the rows under it. Never derived from Identity.
/// </param>
public record SpecVerdict(string Identity, string Outcome, Guid RunId, DateTimeOffset? FinishedAt,
    string? Tag = null, string? Parent = null)
{
    /// <summary>
    /// A pass on retry is green for gate purposes — the spec proved the behaviour — but it is
    /// never collapsed into a clean pass anywhere it renders: flakiness is its own signal. An
    /// Acceptance spec not yet passing (bobcat#545) is not green: the slice it proves is not built yet.
    /// </summary>
    public bool Green => CritterStack.Coordination.Runs.SpecOutcomes.IsGreen(Outcome);

    /// <summary>An Acceptance spec not yet passing (bobcat#545): not green, and not a failure either.</summary>
    public bool AcceptanceFailing => CritterStack.Coordination.Runs.SpecOutcomes.IsAcceptanceFailing(Outcome);

    /// <summary>
    /// Whether an identity has the shape of a spec identity, <c>{Feature}/{Scenario}</c>: the only kind a slice binds.
    /// </summary>
    /// <remarks>
    /// The sweep no longer records a forwarded plain test (<see cref="BobcatScenario.Forwarded"/>, critterstack#18), but
    /// verdicts recorded before carry no mark saying where they came from. A forwarded test's uid is the worker framework's
    /// test id (xUnit's hash of the method, an MTP node id, a dotted name), which has no feature, so no slash before its
    /// first character; the fold drops those (<see cref="SpecEvidenceObservation.MergedWith"/>). A forwarded uid that
    /// happens to hold a slash is kept: a few bytes, never a lost spec.
    /// </remarks>
    public static bool IsSpecIdentity(string identity) => identity.IndexOf('/') > 0;
}

/// <summary>
/// What the evidence sweep last concluded, or why it couldn't. Evidence accumulates across runs —
/// a slice node is done when every bound identity's latest completed verdict is green, whichever
/// runs produced them — matching how Bobcat's own slice-coverage view reads the same data.
/// </summary>
/// <remarks>
/// That fold used to be per-identity and tag-blind, which is right for one person running a suite
/// and wrong the moment several agents run it at once (issue #29). Each agent runs the WHOLE suite
/// from its own worktree, holding only its own slice's work, so it reports on every other slice's
/// identities from a tree that does not contain their fixes — and last-writer-wins meant a slice
/// that had gone green un-finished as soon as a neighbour's agent finished a run.
///
/// So the fold is per identity AND tag, and the gate reads only what a run was entitled to speak
/// about. Untagged runs are unchanged in every respect.
/// </remarks>
public record SpecEvidenceObservation(
    IReadOnlyList<SpecVerdict> Verdicts,
    string? Error,
    DateTimeOffset ObservedAt)
{
    /// <summary>
    /// Change detection compares identity + outcome only. A re-run re-proving the same verdict
    /// moves RunId/FinishedAt but is not news — recording it would make every sweep an event
    /// (the AgentSessionObservation lesson). A changed OUTCOME is exactly the news.
    /// </summary>
    /// <summary>
    /// This observation folded over an earlier one: the newest verdict per identity AND tag, with
    /// the newer sweep's error and timestamp.
    /// </summary>
    /// <remarks>
    /// The fold has to live here, on the thing that gets PERSISTED, because that is the only place
    /// it survives (issue #33). It was first written on <see cref="SpecEvidenceCache"/>, which the
    /// observation reader builds fresh on every read — so it folded a single observation into an
    /// empty dictionary and accumulated nothing, while <c>SpecEvidenceState.Apply</c> replaced the
    /// stored document wholesale each sweep. The intent of #32 was right and the placement was not.
    ///
    /// A verdict is a fact about a run that happened. <c>GET /api/runs</c> is a recent-runs window
    /// — it went from 148 entries to 5 during one chapter run — so a fold that forgets whatever
    /// scrolled off makes finished slices un-finish for no reason a reader can see.
    ///
    /// It keeps spec identities only (<see cref="SpecVerdict.IsSpecIdentity"/>, critterstack#18): a store written before
    /// the sweep left out forwarded plain tests held them as six verdicts in seven, and this is where they go, on the
    /// first change the store folds and in the daily compaction's <c>Compacted&lt;SpecEvidenceState&gt;</c>. Every verdict
    /// a slice can bind is a spec identity, so none of those is lost.
    /// </remarks>
    public SpecEvidenceObservation MergedWith(SpecEvidenceObservation newer)
    {
        var latest = new Dictionary<(string Identity, string? Tag), SpecVerdict>();

        foreach (var verdict in Verdicts.Concat(newer.Verdicts))
        {
            if (!SpecVerdict.IsSpecIdentity(verdict.Identity)) continue;

            var key = (verdict.Identity, verdict.Tag);
            if (latest.TryGetValue(key, out var known)
                && (known.FinishedAt ?? DateTimeOffset.MinValue) > (verdict.FinishedAt ?? DateTimeOffset.MinValue))
            {
                continue;
            }

            latest[key] = verdict;
        }

        return newer with
        {
            Verdicts = latest.Values
                .OrderBy(x => x.Identity, StringComparer.Ordinal)
                .ThenBy(x => x.Tag, StringComparer.Ordinal)
                .ToList()
        };
    }

    public bool SameAs(SpecEvidenceObservation other)
        => Error == other.Error
           && Verdicts.Count == other.Verdicts.Count
           && Verdicts.Zip(other.Verdicts)
               .All(x => x.First.Identity == x.Second.Identity
                         && x.First.Outcome == x.Second.Outcome
                         && x.First.Tag == x.Second.Tag
                         && x.First.Parent == x.Second.Parent);

    /// <summary>Nothing observed yet — what a fold starts from.</summary>
    public static readonly SpecEvidenceObservation None = new([], null, DateTimeOffset.MinValue);

    /// <summary>
    /// The verdicts of this (merged) evidence that are not already in <paramref name="earlier"/>,
    /// verbatim, per identity and tag. Every one of them won the merge, so its
    /// <c>FinishedAt</c> is no older than the one it replaces, and folding just these over
    /// <paramref name="earlier"/> with <see cref="MergedWith"/> gives back this evidence exactly.
    /// </summary>
    public IReadOnlyList<SpecVerdict> VerdictsChangedFrom(SpecEvidenceObservation earlier)
    {
        var known = new Dictionary<(string Identity, string? Tag), SpecVerdict>();
        foreach (var verdict in earlier.Verdicts) known[(verdict.Identity, verdict.Tag)] = verdict;

        return Verdicts
            .Where(x => !known.TryGetValue((x.Identity, x.Tag), out var was) || was != x)
            .ToList();
    }
}

/// <summary>Read-time snapshot of spec evidence, keyed by identity — the slice-node twin of
/// <see cref="BobcatStatusCache"/>, with the same unknown-vs-waiting discipline: unreachable
/// evidence renders a slice "unknown", never "waiting".</summary>
public sealed class SpecEvidenceCache
{
    private readonly Lock _gate = new();
    private SpecEvidenceObservation _latest = new([], null, DateTimeOffset.MinValue);
    private VerdictIndex? _index;

    /// <summary>
    /// Take this observation as what is known. Accumulation is NOT done here — see
    /// <see cref="SpecEvidenceObservation.MergedWith"/> — because this cache is rebuilt on every
    /// read, so anything it folded lived for one request (issue #33). What it is handed has
    /// already been folded, and persisted.
    /// </summary>
    public bool Upsert(SpecEvidenceObservation observation)
    {
        lock (_gate)
        {
            var changed = !_latest.SameAs(observation);
            _latest = observation;
            _index = null;
            return changed;
        }
    }

    /// <summary>Whether an evidence sweep has ever completed.</summary>
    public bool Observed
    {
        get { lock (_gate) return _latest.ObservedAt != DateTimeOffset.MinValue; }
    }

    public string? Error
    {
        get { lock (_gate) return _latest.Error; }
    }

    /// <summary>Every verdict held, per identity and tag.</summary>
    public IReadOnlyList<SpecVerdict> Verdicts
    {
        get { lock (_gate) return _latest.Verdicts; }
    }

    /// <summary>
    /// The verdict this node is entitled to read for one identity (issue #29).
    /// </summary>
    /// <param name="plan">The asking node's plan slug; with <paramref name="nodeId"/>, identifies
    /// which runs may answer. Both null asks the old, tag-blind question, which is what every
    /// caller outside a chapter run wants.</param>
    /// <param name="nodeId">The asking node's id. See <see cref="RunTag.Matches"/> for which tag
    /// shapes count as this node's, and why the match is deliberately not fuzzy.</param>
    /// <remarks>
    /// <para>
    /// Precedence is the point. A run tagged for THIS node is its agent proving its own work, so
    /// it wins. An untagged run is somebody running the suite for real — CI, or a person — and is
    /// the fallback. A run tagged for ANOTHER node is deliberately ignored rather than treated as
    /// stale-but-usable: it came from a worktree that by construction does not contain this
    /// slice's work, so it is not weak evidence, it is evidence about a different tree.
    /// </para>
    /// <para>
    /// A data-driven method's identity has no verdict of its own since its rows became
    /// specifications (bobcat#569): each row reports under its own identity and names the method in
    /// <see cref="SpecVerdict.Parent"/>. So the method's verdict is its rows', each row read by the
    /// rules above, folded with <see cref="CritterStack.Coordination.Runs.SpecOutcomes.Fold"/>: failed when any
    /// row failed, green only when every row passed. A verdict recorded under the method's identity
    /// before it had rows still counts, until the rows are newer: the history continues through the
    /// parent rather than starting over as a new spec.
    /// </para>
    /// </remarks>
    public SpecVerdict? VerdictFor(string identity, string? plan = null, string? nodeId = null)
    {
        lock (_gate)
        {
            var index = _index ??= new VerdictIndex(_latest.Verdicts);

            var own = entitled(index.Of(identity), plan, nodeId);
            var rows = index.RowsOf(identity)
                .GroupBy(x => x.Identity, StringComparer.Ordinal)
                .Select(g => entitled(g.ToList(), plan, nodeId))
                .OfType<SpecVerdict>()
                .ToList();

            if (rows.Count == 0) return own;

            var latestRow = rows.OrderByDescending(x => x.FinishedAt ?? DateTimeOffset.MinValue).First();
            var folded = latestRow with
            {
                Identity = identity,
                Outcome = CritterStack.Coordination.Runs.SpecOutcomes.Fold(rows.Select(x => x.Outcome))!,
                Parent = null
            };

            return own is not null && (own.FinishedAt ?? DateTimeOffset.MinValue) > (folded.FinishedAt ?? DateTimeOffset.MinValue)
                ? own
                : folded;
        }
    }

    /// <summary>
    /// The stored verdicts by identity and by parent, built once per filled cache (#19): a derivation
    /// asks for every bound spec of every slice, and a scan of every stored verdict per ask was 42
    /// million comparisons on a busy box. Each list keeps the stored order, so ties between equally
    /// old verdicts break exactly as the scan broke them. Built on first use, under the cache's lock,
    /// and dropped by <see cref="Upsert"/>, so a plan with no slices never pays for it.
    /// </summary>
    private sealed class VerdictIndex
    {
        private static readonly IReadOnlyList<SpecVerdict> _none = [];

        private readonly Dictionary<string, List<SpecVerdict>> _byIdentity = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<SpecVerdict>> _byParent = new(StringComparer.Ordinal);

        public VerdictIndex(IReadOnlyList<SpecVerdict> verdicts)
        {
            foreach (var verdict in verdicts)
            {
                add(_byIdentity, verdict.Identity, verdict);
                if (verdict.Parent is not null) add(_byParent, verdict.Parent, verdict);
            }
        }

        /// <summary>The verdicts recorded under this identity.</summary>
        public IReadOnlyList<SpecVerdict> Of(string identity)
            => _byIdentity.TryGetValue(identity, out var found) ? found : _none;

        /// <summary>The verdicts that name this identity as their method.</summary>
        public IReadOnlyList<SpecVerdict> RowsOf(string identity)
            => _byParent.TryGetValue(identity, out var found) ? found : _none;

        private static void add(Dictionary<string, List<SpecVerdict>> map, string key, SpecVerdict verdict)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(verdict);
        }
    }

    private static SpecVerdict? entitled(IReadOnlyList<SpecVerdict> candidates, string? plan, string? nodeId)
    {
        if (candidates.Count == 0) return null;

        if (plan is not null && nodeId is not null)
        {
            var mine = newest(candidates.Where(x => RunTag.Matches(x.Tag, plan, nodeId)));
            if (mine is not null) return mine;
        }

        return newest(candidates.Where(x => x.Tag is null));
    }

    private static SpecVerdict? newest(IEnumerable<SpecVerdict> verdicts)
        => verdicts
            .OrderByDescending(x => x.FinishedAt ?? DateTimeOffset.MinValue)
            .FirstOrDefault();
}
