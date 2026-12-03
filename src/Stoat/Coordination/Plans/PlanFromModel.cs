using System.Text;
using Bobcat.EventModel;
using JasperFx.Descriptors;
using JasperFx.Events.EventModeling;

namespace Stoat.Coordination.Plans;

/// <summary>What a plan's test-run gates are grouped by: one gate per module (the slices' <c>Domain</c>) or per chapter.</summary>
public enum GateGrouping
{
    /// <summary>Module when every slice names one, else chapter when any slice names one, else module when any does, else one
    /// gate for the whole model.</summary>
    Auto,
    Module,
    Chapter
}

/// <summary>
/// How a plan is made from a model. Every field is optional: the slug is the model's name in kebab case, the title says
/// which model, the integration branch is the slug, and the gates are grouped by <see cref="GateGrouping.Auto"/>.
/// </summary>
/// <param name="Repository">The application's <c>owner/name</c>, written on each gate as the checkout its steps run in.
/// Null: the gates name no repository.</param>
/// <param name="IncludeDerived">Make a node for every slice, the derived-only ones included (critterstack#23). By default a
/// slice nobody declared that binds no specification gets no node: see <see cref="PlanFromModel.IsDerivedOnly"/>.</param>
/// <param name="SpecProjects">The spec projects behind the spec runs' halves of the model (critterstack#28,
/// <see cref="Plans.SpecProjects.Find"/>), which each gate's test step is written from. None: no gate gets a step.</param>
public record PlanFromModelOptions(
    string? Slug = null,
    string? Title = null,
    string? Branch = null,
    GateGrouping Gates = GateGrouping.Auto,
    string? Repository = null,
    bool IncludeDerived = false,
    IReadOnlyList<SpecProject>? SpecProjects = null);

/// <summary>A plan derived from a model alone, before it meets any plan already stored.</summary>
/// <param name="Document">The plan, parsed back through <see cref="PlanParser"/>, so it is exactly what an import reads.</param>
/// <param name="Yaml">The same plan as the YAML document an import takes.</param>
/// <param name="GroupedBy">What the gates were grouped by: <c>module</c>, <c>chapter</c> or <c>model</c> (one gate).</param>
/// <param name="Notes">What the derivation could not take from the model as it is, a line each.</param>
public record DerivedPlan(PlanDocument Document, string Yaml, string GroupedBy, IReadOnlyList<string> Notes)
{
    /// <summary>The slices the plan leaves out because they are only derived and bind no specification
    /// (<see cref="PlanFromModel.IsDerivedOnly"/>), by name in the model's order. Empty with
    /// <see cref="PlanFromModelOptions.IncludeDerived"/>.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];

    /// <summary>The gates no spec project gave a test step (critterstack#28), and why, in the plan's order.</summary>
    public IReadOnlyList<GateWithoutStep> NeedsStep { get; init; } = [];
}

/// <summary>A node the model no longer derives that stays in the plan, and why.</summary>
public record KeptNode(string Id, string Why);

/// <summary>
/// A derived plan folded into the one already stored, ready for the import: <see cref="Yaml"/> is what
/// <see cref="ImportPlan"/> diffs in, and the lists say what that diff will be.
/// </summary>
/// <param name="Refusal">Why nothing should be imported, or null.</param>
public record PlanFromModelMerge(
    string Slug,
    bool Creates,
    string? Yaml,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> Removed,
    IReadOnlyList<KeptNode> Kept,
    IReadOnlyList<string> Notes,
    string? Refusal = null)
{
    /// <summary>The plan's gates that still have no step once the run is imported, and why (critterstack#28): a gate the
    /// model wrote no step for and nobody has declared one on.</summary>
    public IReadOnlyList<GateWithoutStep> NeedsStep { get; init; } = [];

    public static PlanFromModelMerge Refused(string slug, string why, IReadOnlyList<string> notes)
        => new(slug, false, null, [], [], [], [], notes, why);
}

/// <summary>
/// Plan-from-model (critterstack#7): a coordination plan derived from the merged Event Model critterstack already receives
/// (<c>PUT /api/event-model</c>), never from building or running the application.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Derive"/> is pure over the model: one <c>slice</c> node per slice, carrying its pattern, module and the
/// <c>{Feature}/{Scenario}</c> identities bound to it; one <c>test-run-gate</c> per module or chapter, depending on that
/// group's slices; and one <c>review</c> node depending on every gate, before the plan's pull request from its integration
/// branch. Edges come from the model: a view depends on the slices emitting an event it reads, an automation on the slices
/// emitting (or publishing) its trigger (by type, or by its trigger label naming an event), a query on the views projecting what it reads, and a translation and a command on
/// no slice. An edge that would close a cycle is left out and said.
/// </para>
/// <para>
/// ⚠️ A slice that is only derived from code (no declaration on any rung) and binds no specification gets no node unless
/// <see cref="PlanFromModelOptions.IncludeDerived"/> asks (critterstack#23): a <c>GET</c> route, an inline snapshot, a
/// trigger event. No spec is ever written for one, so its node would read <c>unrealized</c> forever and hold its gate and
/// the review with it (<c>a_derived_slice_no_spec_binds_never_holds_a_gate</c>). It is listed in
/// <see cref="DerivedPlan.LeftOut"/>, so nothing disappears unsaid.
/// </para>
/// <para>
/// Each gate's test step comes from the spec runs' halves of the model (critterstack#28): the spec project
/// <see cref="SpecProjects.Find"/> found behind a half, its <c>dotnet test</c> filtered to the gate's chapter by the
/// namespace <c>write-specs</c> lays it out in, and the gate's <c>repo:</c> the checkout it was pushed from. A gate no
/// project can be said to hold the specs of keeps the brief alone and is listed in <see cref="DerivedPlan.NeedsStep"/>.
/// ⚠️ A step a person declared or edited on a gate is never replaced by a re-run (<c>carry</c>).
/// </para>
/// <para>
/// <see cref="Merge"/> is pure over the derived plan, the stored one and what has been worked on, and its YAML goes through
/// the ordinary <see cref="ImportPlan"/> diff, so a re-run on an unchanged model appends nothing. The model owns the slice,
/// gate and review nodes and the edges between them; everything else a person put in the plan stays: its other nodes, its
/// header, their edges, and on the model's own nodes every field the model says nothing about (a brief, gate steps,
/// resources, the model and skills, an assignee). ⚠️ A node the model no longer derives is removed only when nobody worked
/// on it (claimed, reported, ran its gate, reviewed) and nothing else in the plan depends on it
/// (<c>a_slice_dropped_from_the_board_is_never_removed_once_someone_worked_on_it</c>).
/// </para>
/// </remarks>
public static class PlanFromModel
{
    /// <summary>The review node's id.</summary>
    public const string ReviewId = "review";

    /// <summary>Prefix of every gate's id: <c>gate-{group}</c>.</summary>
    public const string GatePrefix = "gate-";

    // Slices are records, so two with the same shape are equal: every map here is by the slice itself
    private static readonly IEqualityComparer<EventModelSliceDescriptor> bySlice = ReferenceEqualityComparer.Instance;

    /// <summary>The kinds the model owns in a plan made from it.</summary>
    public static bool IsModelShaped(PlanNode node)
        => node.Kind is PlanNodeKind.Slice or PlanNodeKind.TestRunGate or PlanNodeKind.Review;

    /// <summary>
    /// Whether a slice is only derived and has nothing to prove (critterstack#23): no claim on it came from the Declared rung
    /// (an unattributed slice reads as declared) and it binds no specification. What a producer reads out of the code alone,
    /// such as a <c>GET</c> route, an inline snapshot or a cross-chapter trigger event, for which no spec is ever written.
    /// </summary>
    public static bool IsDerivedOnly(EventModelSliceDescriptor slice)
        => !slice.HasRung(EventModelProvenance.Declared)
           && !slice.Specifications.Any(x => !string.IsNullOrWhiteSpace(x.Identity));

    // ------------------------------------------------------------------------------------------
    // Derive
    // ------------------------------------------------------------------------------------------

    public static DerivedPlan Derive(EventModelDescriptor model, PlanFromModelOptions? options = null)
    {
        options ??= new PlanFromModelOptions();
        var notes = new List<string>();

        var slug = options.Slug is { Length: > 0 } given ? given : SlugFor(model.Name);
        var branch = options.Branch is { Length: > 0 } named ? named : slug;
        var title = options.Title is { Length: > 0 } t ? t : $"{model.Name}, from its Event Model";

        var everySlice = model.Slices.Where(x => !string.IsNullOrWhiteSpace(x.Name)).ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);

        // One node per slice, in the model's order. Ids are the slice names in kebab case; two names that read the same
        // in kebab case take -2, -3 in that order, so the same model always gets the same ids. Every slice takes its id,
        // the ones left out included, so leaving them out never renames a node a plan made with them already has.
        var sliceIds = new Dictionary<EventModelSliceDescriptor, string>(bySlice);
        foreach (var slice in everySlice) sliceIds[slice] = unique(IdFor(slice.Name), used);

        // A slice that is only derived and binds no specification has nothing a spec could prove: no node, no gate edge
        List<EventModelSliceDescriptor> leftOut = options.IncludeDerived ? [] : everySlice.Where(IsDerivedOnly).ToList();
        var slices = everySlice.Except(leftOut, bySlice).ToList();

        var patterns = slices.ToDictionary(x => x, x => patternOf(x, notes), bySlice);
        var edges = edgesOf(slices, patterns, sliceIds, notes);

        var nodes = new List<PlanNode>();
        foreach (var slice in slices)
        {
            var specs = slice.Specifications
                .Select(x => x.Identity)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();

            if (specs.Count == 0)
                notes.Add($"slice '{slice.Name}' has no bound specification, so its node reads unrealized until write-specs' specs reach the model");

            nodes.Add(new PlanNode
            {
                Id = sliceIds[slice],
                Kind = PlanNodeKind.Slice,
                Title = slice.Name,
                Slice = slice.Name,
                Pattern = patterns[slice],
                Domain = blank(slice.Domain),
                Specs = specs,
                DependsOn = edges[slice].Select(x => sliceIds[x]).ToList()
            });
        }

        // One gate per module or chapter, depending on that group's slices.
        var (groupedBy, groups) = groupsOf(slices, options.Gates, model.Name);
        var gateIds = new List<string>();
        var needsStep = new List<GateWithoutStep>();
        foreach (var (group, members, chaptered) in groups)
        {
            var id = unique(GatePrefix + IdFor(group), used);
            gateIds.Add(id);

            var what = groupedBy == "model" ? $"the {group} model" : $"{groupedBy} {group}";
            var (steps, repository, why) = stepsFor(groupedBy, group, chaptered, options);
            if (why is not null) needsStep.Add(new GateWithoutStep(id, why));

            var repo = blank(options.Repository) ?? repository;
            var proves = $"Every specification bound to the slices of {what} passes in one run on the integration branch `{branch}`. ";
            nodes.Add(new PlanNode
            {
                Id = id,
                Kind = PlanNodeKind.TestRunGate,
                Title = groupedBy == "model" ? $"{group}: every spec green" : $"{group} {groupedBy}: every spec green",
                Repo = repo,
                Steps = steps,
                Brief = steps.Count == 0
                    ? proves + $"Run the application's spec project through `critterstack gate exec {slug}/{id} -- <the test command>`, "
                             + "or declare that command as one of this gate's steps."
                    : proves + $"Run `critterstack gate run {slug}/{id}` from a checkout of {(repo is null ? "the application" : $"`{repo}`")}: "
                             + (steps.Count == 1
                                 ? $"its step runs `{steps[0].Run}`."
                                 : $"its steps run {string.Join(" and ", steps.Select(x => $"`{x.Run}`"))}."),
                DependsOn = members.Select(x => sliceIds[x]).ToList()
            });
        }

        // The review, before the plan's pull request.
        var review = unique(ReviewId, used);
        nodes.Add(new PlanNode
        {
            Id = review,
            Kind = PlanNodeKind.Review,
            Title = $"Review {model.Name} on {branch}",
            Brief = $"Review the integration branch `{branch}` as a whole against the {model.Name} Event Model, before its pull request "
                    + "to the default branch: record each finding with submit_review, or ask a person to sign off a review that found none.",
            DependsOn = gateIds
        });

        var document = new PlanDocument
        {
            Schema = 1,
            Plan = slug,
            Title = title,
            Branch = branch,
            Repos = new Dictionary<string, string>(),
            // Left out of the YAML, so a new plan takes the colour the server assigns
            Color = null!,
            Nodes = nodes,
            InDependencyOrder = nodes
        };

        var yaml = PlanParser.Export(document);
        var parsed = PlanParser.Parse(yaml);
        if (!parsed.Succeeded)
        {
            throw new InvalidOperationException(
                $"the plan derived from model '{model.Name}' does not parse: {string.Join("; ", parsed.Errors)}");
        }

        return new DerivedPlan(parsed.Document!, yaml, groupedBy, notes)
        {
            LeftOut = leftOut.Select(x => x.Name).ToList(),
            NeedsStep = needsStep
        };
    }

    /// <summary>The step id of a gate whose specs are in one project.</summary>
    public const string SpecStepId = "specs";

    /// <summary>
    /// A gate's test steps from the spec projects behind the model (critterstack#28): one per project holding the gate's
    /// specs, its <c>dotnet test</c> filtered to the gate's chapter, and the repository they were pushed from when they agree
    /// on one. No steps, and why, when no project can be said to hold them: a person declares the command.
    /// </summary>
    /// <remarks>
    /// A chapter's specs are found by namespace, the layout <c>write-specs</c> writes (Bobcat.EventModel's
    /// <see cref="ModelLayout"/>: <c>{spec root}.{chapter as an identifier}</c>), and only a namespace the project's sources
    /// really declare is written. A module's specs are not laid out by module, so a module gate gets no step; the model's own
    /// gate (one for the whole model) runs each project whole. The filter is xUnit v3's <c>--filter-namespace</c>, so a
    /// chapter gate over a project of another framework gets no step either.
    /// </remarks>
    private static (List<GateStep> Steps, string? Repository, string? Why) stepsFor(string groupedBy, string group, bool named,
        PlanFromModelOptions options)
    {
        // A repository given for the plan is the checkout the steps run in: a project pushed from another is not this plan's
        var projects = (options.SpecProjects ?? [])
            .Where(x => blank(options.Repository) is not { } repository || x.Repository is null
                        || string.Equals(x.Repository, repository, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (projects.Count == 0)
        {
            return ([], null, "no spec run's half of the model names a spec project in a checkout on this machine; "
                              + "run the specs with a critterstack listening, then run model plan again, or declare the test command");
        }

        if (groupedBy == "module")
        {
            return ([], null, "specs are laid out by chapter, not module, so no filter picks out this module's specs; "
                              + "declare the test command, or make the plan with --gates chapter");
        }

        if (groupedBy == "chapter" && !named)
            return ([], null, "its slices name no chapter, so no namespace holds just their specs; declare the test command");

        var found = new List<(SpecProject Project, string? Namespace)>();
        var reasons = new List<string>();
        foreach (var project in projects)
        {
            if (groupedBy != "chapter")
            {
                found.Add((project, null));
                continue;
            }

            var folder = ModelLayout.ChapterFolder(group);
            if (folder is null || namespaceOf(project, folder) is not { } ns)
            {
                reasons.Add($"{project.Assembly} declares no namespace for chapter {group} ({ModelLayout.NamespaceFor(project.Assembly, folder)})");
                continue;
            }

            if (project.Framework != SpecProject.Xunit)
            {
                reasons.Add($"{project.Assembly} is {(project.Framework is null ? "not known to be" : $"a {project.Framework} project, not")} an xUnit project, "
                            + "so --filter-namespace cannot pick out the chapter's specs");
                continue;
            }

            found.Add((project, ns));
        }

        if (found.Count == 0) return ([], null, string.Join("; ", reasons) + "; declare the test command");

        var steps = found.Select(x => new GateStep(
                found.Count == 1 ? SpecStepId : IdFor(x.Project.Assembly),
                x.Namespace is null ? $"every spec in {x.Project.Assembly}" : $"the {group} specs in {x.Project.Assembly}",
                $"dotnet test --project {shellWord(x.Project.Project)}" + (x.Namespace is null ? "" : $" --filter-namespace {x.Namespace}")))
            .ToList();

        var repositories = found.Select(x => x.Project.Repository).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (steps, repositories.Count == 1 ? repositories[0] : null, null);
    }

    /// <summary>
    /// The namespace holding a chapter's specs in a project: <c>{assembly}.{folder}</c> when its sources declare it (or one
    /// under it), else the one namespace they declare that ends at a <c>{folder}</c> segment. Null for none, or more than one.
    /// </summary>
    private static string? namespaceOf(SpecProject project, string folder)
    {
        bool within(string declared, string ns) => declared == ns || declared.StartsWith(ns + ".", StringComparison.Ordinal);

        var expected = ModelLayout.NamespaceFor(project.Assembly, folder);
        if (project.Namespaces.Any(x => within(x, expected))) return expected;

        var candidates = project.Namespaces
            .Select(x => x.Split('.'))
            .Select(parts => Array.IndexOf(parts, folder) is var at and > 0 ? string.Join('.', parts[..(at + 1)]) : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    /// <summary>A word as a shell reads it back: quoted when it holds anything the shell would split or expand.</summary>
    private static string shellWord(string word)
        => word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '/' or '-' or '_')
            ? word
            : $"'{word.Replace("'", "'\\''")}'";

    /// <summary>The slug a model's plan takes when none is given: its name in kebab case.</summary>
    public static string SlugFor(string modelName)
    {
        var id = IdFor(modelName);
        return id.Length == 0 ? "event-model" : id;
    }

    /// <summary>
    /// A name as a node id: lower-case kebab, a word break at every case change, digit run and non-alphanumeric
    /// (<c>SwipeOnDog</c> and <c>Swipe on dog</c> are both <c>swipe-on-dog</c>).
    /// </summary>
    public static string IdFor(string name)
    {
        var builder = new StringBuilder();
        char? previous = null;
        foreach (var c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                previous = null;
                if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
                continue;
            }

            var breaks = previous is { } p && (
                (char.IsAsciiLetterLower(p) && char.IsAsciiLetterUpper(c))
                || (char.IsAsciiDigit(p) != char.IsAsciiDigit(c) && char.IsAsciiLetterUpper(c)));
            if (breaks && builder.Length > 0 && builder[^1] != '-') builder.Append('-');

            builder.Append(char.ToLowerInvariant(c));
            previous = c;
        }

        return builder.ToString().Trim('-');
    }

    private static string unique(string id, HashSet<string> used)
    {
        if (id.Length == 0) id = "slice";
        var candidate = id;
        for (var n = 2; !used.Add(candidate); n++) candidate = $"{id}-{n}";
        return candidate;
    }

    private static string? blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A type's identity in the model: its full name, else its short one.</summary>
    private static string? keyOf(TypeDescriptor? type)
        => type is null ? null : blank(type.FullName) ?? blank(type.Name);

    private static IEnumerable<string> keysOf(IEnumerable<TypeDescriptor>? types)
        => (types ?? []).Select(keyOf).OfType<string>();

    /// <summary>The slice's pattern, or the nearest reading of it when the model left it out (said).</summary>
    private static SlicePatternKind patternOf(EventModelSliceDescriptor slice, List<string> notes)
    {
        if (slice.Pattern is { } pattern && Enum.TryParse<SlicePatternKind>(pattern.ToString(), out var kind)) return kind;

        var read = slice.CommandType is not null || slice.EmittedEvents.Count > 0
            ? SlicePatternKind.Command
            : slice.ReadModelTypes.Count > 0 || slice.ProjectionTypes.Count > 0
                ? SlicePatternKind.View
                : SlicePatternKind.Command;
        notes.Add($"slice '{slice.Name}' has no pattern in the model; read as {PlanWire.ToWire(read)}");
        return read;
    }

    /// <summary>
    /// Every slice's dependencies on other slices, in the model's order. An edge that would close a cycle (two automations
    /// each triggered by what the other emits) is left out and said: the plan import refuses a cycle, and which way the
    /// work should go is the person's call, not this function's.
    /// </summary>
    private static Dictionary<EventModelSliceDescriptor, List<EventModelSliceDescriptor>> edgesOf(
        List<EventModelSliceDescriptor> slices,
        Dictionary<EventModelSliceDescriptor, SlicePatternKind> patterns,
        Dictionary<EventModelSliceDescriptor, string> ids,
        List<string> notes)
    {
        // Who emits each event (or publishes each message), by type and by its name as a board would write it, and who
        // projects each read model
        var emitters = new Dictionary<string, List<EventModelSliceDescriptor>>(StringComparer.Ordinal);
        var emittersByName = new Dictionary<string, List<EventModelSliceDescriptor>>(StringComparer.Ordinal);
        var projectors = new Dictionary<string, List<EventModelSliceDescriptor>>(StringComparer.Ordinal);
        foreach (var slice in slices)
        {
            foreach (var key in keysOf(slice.EmittedEvents).Concat(keysOf(slice.PublishedMessages)).Distinct())
                add(emitters, key, slice);

            foreach (var name in slice.EmittedEvents.Concat(slice.PublishedMessages).Select(x => wordsOf(x.Name)).Where(x => x.Length > 0).Distinct())
                add(emittersByName, name, slice);

            if (patterns[slice] == SlicePatternKind.View)
            {
                foreach (var key in keysOf(slice.ReadModelTypes).Concat(keysOf(slice.ProjectionTypes)).Distinct())
                    add(projectors, key, slice);
            }
        }

        var edges = slices.ToDictionary(x => x, _ => new List<EventModelSliceDescriptor>(), bySlice);

        foreach (var slice in slices)
        {
            var upstream = patterns[slice] switch
            {
                // A view depends on the slices emitting the events it reads
                SlicePatternKind.View => keysOf(slice.ConsumedEvents).SelectMany(x => emitters.GetValueOrDefault(x) ?? []),

                // An automation on the slices emitting (or publishing) what triggers it. A board's automation names its
                // trigger only as a label ("Dog Liked"), until the code's half of the model says the type
                SlicePatternKind.Automation => keysOf(slice.ConsumedEvents).Concat(keysOf([slice.TriggerType!]))
                    .Distinct()
                    .SelectMany(x => emitters.GetValueOrDefault(x) ?? [])
                    .Concat(wordsOf(slice.TriggerLabel) is { Length: > 0 } label ? emittersByName.GetValueOrDefault(label) ?? [] : []),

                // A query on the views projecting what it reads
                SlicePatternKind.Query => keysOf(slice.ReadsFrom).Concat(keysOf(slice.ReadModelTypes))
                    .Distinct()
                    .SelectMany(x => projectors.GetValueOrDefault(x) ?? []),

                // A translation sits at the edge, and a command starts from a person or a system: no slice upstream
                _ => []
            };

            foreach (var dependency in upstream.Distinct())
            {
                if (ReferenceEquals(dependency, slice) || edges[slice].Contains(dependency)) continue;

                if (reaches(dependency, slice, edges))
                {
                    notes.Add($"left out '{ids[slice]}' depending on '{ids[dependency]}': it would close a cycle with what the model "
                              + "already ties the other way; link them by hand if the work should go that way");
                    continue;
                }

                edges[slice].Add(dependency);
            }
        }

        // Each node's edges in the model's order, so the same model always writes the same plan
        var order = slices.Select((x, i) => (x, i)).ToDictionary(x => x.x, x => x.i, bySlice);
        foreach (var list in edges.Values) list.Sort((a, b) => order[a].CompareTo(order[b]));
        return edges;

        static void add(Dictionary<string, List<EventModelSliceDescriptor>> map, string key, EventModelSliceDescriptor slice)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            if (!list.Contains(slice)) list.Add(slice);
        }
    }

    /// <summary>A name as words for matching a label to a type: letters and digits only, lower case
    /// (<c>Dog Liked</c> and <c>DogLiked</c> are both <c>dogliked</c>).</summary>
    private static string wordsOf(string? name)
        => name is null ? "" : new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Whether <paramref name="from"/> already depends, through any path, on <paramref name="to"/>.</summary>
    private static bool reaches(EventModelSliceDescriptor from, EventModelSliceDescriptor to,
        Dictionary<EventModelSliceDescriptor, List<EventModelSliceDescriptor>> edges)
    {
        var seen = new HashSet<EventModelSliceDescriptor>(bySlice);
        var stack = new Stack<EventModelSliceDescriptor>([from]);
        while (stack.TryPop(out var next))
        {
            if (ReferenceEquals(next, to)) return true;
            if (!seen.Add(next)) continue;
            foreach (var dependency in edges[next]) stack.Push(dependency);
        }

        return false;
    }

    /// <summary>The gates' groups, in the order their first slice appears in the model. <c>Named</c> is false for the
    /// model's own group, of the slices naming no module (or chapter).</summary>
    private static (string GroupedBy, List<(string Group, List<EventModelSliceDescriptor> Members, bool Named)> Groups) groupsOf(
        List<EventModelSliceDescriptor> slices, GateGrouping grouping, string model)
    {
        // Auto: module when every slice names one, else chapter when any does, else module when any does, else one gate
        var by = grouping switch
        {
            GateGrouping.Module => "module",
            GateGrouping.Chapter => "chapter",
            _ when slices.Count > 0 && slices.All(x => blank(x.Domain) is not null) => "module",
            _ when slices.Any(x => blank(x.Chapter) is not null) => "chapter",
            _ when slices.Any(x => blank(x.Domain) is not null) => "module",
            _ => "model"
        };

        var groups = new List<(string Group, List<EventModelSliceDescriptor> Members, bool Named)>();
        foreach (var slice in slices)
        {
            // A slice naming no module (or chapter) is the model's own group
            var named = by switch
            {
                "module" => blank(slice.Domain),
                "chapter" => blank(slice.Chapter),
                _ => null
            };
            var key = named ?? model;

            var index = groups.FindIndex(x => string.Equals(x.Group, key, StringComparison.Ordinal));
            if (index < 0) groups.Add((key, [slice], named is not null));
            else groups[index].Members.Add(slice);
        }

        // A model with no slices still gets its one gate, depending on nothing
        if (groups.Count == 0) groups.Add((model, [], false));
        return (by, groups);
    }

    // ------------------------------------------------------------------------------------------
    // Merge
    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// Fold <paramref name="derived"/> into <paramref name="stored"/> (null: no active plan of that slug), keeping what the
    /// model does not own. <paramref name="workedOn"/> answers, for a node of the stored plan, what work it has seen (a
    /// claim, a gate run, review findings), or null for none.
    /// </summary>
    public static PlanFromModelMerge Merge(DerivedPlan derived, PlanDocument? stored, Func<string, string?> workedOn,
        PlanFromModelOptions? options = null)
    {
        options ??= new PlanFromModelOptions();
        var notes = derived.Notes.ToList();
        var slug = derived.Document.Plan;

        if (stored is null)
        {
            return new PlanFromModelMerge(slug, true, derived.Yaml, derived.Document.Nodes.Select(x => x.Id).ToList(), [], [], [], notes)
            {
                NeedsStep = derived.NeedsStep
            };
        }

        var derivedById = derived.Document.Nodes.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var storedById = stored.Nodes.ToDictionary(x => x.Id, StringComparer.Ordinal);

        // A node of another kind holding an id the model wants is somebody else's: never overwritten
        foreach (var node in derived.Document.Nodes)
        {
            if (storedById.TryGetValue(node.Id, out var current) && current.Kind != node.Kind)
            {
                return PlanFromModelMerge.Refused(slug,
                    $"plan '{slug}' already has a {PlanWire.ToWire(current.Kind)} node '{node.Id}' where the model derives a "
                    + $"{PlanWire.ToWire(node.Kind)}; name another plan with a slug, or rename that node", notes);
            }
        }

        // Model-shaped nodes the model no longer derives, and whether each stays
        var leaving = stored.Nodes.Where(x => IsModelShaped(x) && !derivedById.ContainsKey(x.Id)).ToList();

        // A plan that shares no slice with the model, and would lose nodes to it, is another plan with the same slug
        var derivedSlices = derived.Document.Nodes.Where(x => x.Slice is not null).Select(x => x.Slice!).ToHashSet(StringComparer.Ordinal);
        if (leaving.Count > 0 && stored.Nodes.Any(x => x.Kind == PlanNodeKind.Slice)
                              && !stored.Nodes.Any(x => x.Kind == PlanNodeKind.Slice && x.Slice is { } s && derivedSlices.Contains(s)))
        {
            return PlanFromModelMerge.Refused(slug,
                $"plan '{slug}' shares no slice with the model and would lose {leaving.Count} node(s) to it; name another plan with a slug", notes);
        }

        var kept = new Dictionary<string, KeptNode>(StringComparer.Ordinal);
        foreach (var node in leaving)
        {
            if (workedOn(node.Id) is { } why) kept[node.Id] = new KeptNode(node.Id, $"{why}, so it stays though the model no longer derives it");
        }

        // A node a person added that depends on a leaving node keeps it too. A node kept only because it was worked on
        // does not: it is a leftover, and its edges to the model's other leftovers go with them
        var persons = stored.Nodes.Where(x => !IsModelShaped(x)).ToList();
        foreach (var node in leaving.Where(x => !kept.ContainsKey(x.Id)))
        {
            if (persons.FirstOrDefault(x => x.DependsOn.Contains(node.Id)) is { } dependent)
                kept[node.Id] = new KeptNode(node.Id, $"'{dependent.Id}' depends on it, so it stays though the model no longer derives it");
        }

        var removed = leaving.Where(x => !kept.ContainsKey(x.Id)).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);

        // Between two model-shaped nodes the edges are the model's; an edge to anything else is a person's and stays
        bool modelOwns(string id)
            => derivedById.ContainsKey(id) || (storedById.TryGetValue(id, out var node) && IsModelShaped(node));

        var nodes = new List<PlanNode>();
        var added = new List<string>();
        var changed = new List<string>();

        // The stored order first, so a re-run never reorders the plan, then what the model adds, in its order
        foreach (var current in stored.Nodes)
        {
            if (removed.Contains(current.Id)) continue;

            PlanNode next;
            if (derivedById.TryGetValue(current.Id, out var fresh))
            {
                next = carry(fresh, current) with
                {
                    DependsOn = fresh.DependsOn
                        .Concat(current.DependsOn.Where(x => PlanRefs.IsQualified(x) || !modelOwns(x)))
                        .Where(x => PlanRefs.IsQualified(x) || !removed.Contains(x))
                        .Distinct(StringComparer.Ordinal)
                        .ToList()
                };
            }
            else
            {
                next = current with { DependsOn = current.DependsOn.Where(x => PlanRefs.IsQualified(x) || !removed.Contains(x)).ToList() };
            }

            if (!PlanParser.SameNode(current, next)) changed.Add(next.Id);
            nodes.Add(next);
        }

        foreach (var fresh in derived.Document.Nodes.Where(x => !storedById.ContainsKey(x.Id)))
        {
            added.Add(fresh.Id);
            nodes.Add(fresh);
        }

        var merged = stored with
        {
            Title = options.Title is { Length: > 0 } title ? title : stored.Title,
            Branch = options.Branch is { Length: > 0 } branch ? branch : stored.Branch ?? derived.Document.Branch,
            Nodes = nodes,
            InDependencyOrder = nodes
        };

        // A gate still needs a step when the model wrote none and nobody declared one: a person's step on it stands
        var reasons = derived.NeedsStep.ToDictionary(x => x.Id, x => x.Why, StringComparer.Ordinal);
        var needsStep = nodes
            .Where(x => x.Kind == PlanNodeKind.TestRunGate && derivedById.ContainsKey(x.Id) && x.Steps.Count == 0)
            .Select(x => new GateWithoutStep(x.Id, reasons.GetValueOrDefault(x.Id) ?? "it has no step"))
            .ToList();

        return new PlanFromModelMerge(slug, false, PlanParser.Export(merged), added, changed, removed.Order(StringComparer.Ordinal).ToList(),
            kept.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToList(), notes)
        {
            NeedsStep = needsStep
        };
    }

    /// <summary>
    /// The model's node, keeping what a person set on the stored one that the model has no word on: a brief, gate steps,
    /// the checkout, resources, placement, the model and skills, an assignee, exclusivity and the re-verify policy.
    /// </summary>
    private static PlanNode carry(PlanNode fresh, PlanNode current) => fresh with
    {
        Brief = current.Brief ?? fresh.Brief,
        Steps = current.Steps.Count > 0 ? current.Steps : fresh.Steps,
        Repo = fresh.Repo ?? current.Repo,
        Uses = current.Uses,
        Agent = current.Agent,
        Model = current.Model,
        Skills = current.Skills,
        Assignee = current.Assignee,
        Exclusive = current.Exclusive,
        Reverify = current.Reverify
    };
}
