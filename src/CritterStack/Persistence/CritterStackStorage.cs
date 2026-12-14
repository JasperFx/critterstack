using Fisher;
using JasperFx;
using JasperFx.Events;
using JasperFx.Events.Daemon;
using JasperFx.Events.Projections;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using JasperFx.Events.Vectors;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;
using CritterStack.Hosting;
using Weasel.Core;
using Wolverine;
using Wolverine.Fisher;

namespace CritterStack.Persistence;

/// <summary>
/// The Fisher + SQLite twin — the ONE file that wires a concrete store, and the only place in
/// the source tree allowed to say <c>using Fisher</c>. Everything it registers is consumed
/// through the JasperFx.Events seam or Wolverine's store-agnostic handler surface: a second
/// store (Marten on a team Postgres, say) is a sibling of this file and a csproj, not a change
/// to any handler, projection document, endpoint or tool.
///
/// <para>
/// Decided 2026-08-21, narrowed 2026-09-18: the coordination context lives in the host's MAIN
/// store — no ancillary typed store, no store marker on the handlers. That store is registered
/// here, by this application, which is the only shape there is.
///
/// <para>
/// ⚠️ The 08-21 decision also allowed critterstack to run as an ADD-ON inside CritterWatch's host,
/// contributing <see cref="ConfigureProjections"/> to its store. That half is retired. critterstack is
/// a standalone tool; bundling it with CritterWatch is a COMMERCIAL arrangement, not a technical
/// one. Three things make the add-on shape a dead end, and all three would have to be undone
/// deliberately rather than discovered:
/// </para>
/// <para>
/// (1) This project is <c>PackAsTool</c> — there is no library package for another host to
/// reference. (2) <see cref="ConfigureProjections"/> takes Fisher's <c>StoreOptions</c>, so it
/// could only ever have joined CritterWatch's SQLite flavour, not the Marten/Postgres one that
/// is its primary. (3) Since the console folded in on 2026-09-18 this host binds a port,
/// serves a SPA, runs the async daemon and hosts every MCP tool — an application, not a module.
/// </para>
/// <para>
/// What stays true, and is the reason the two stores still read alike: both use string stream
/// identity and the same serialization choices. That is worth keeping for a human comparing
/// them side by side, and for any future migration between them.
/// </para>
/// </summary>
public static class CritterStackStorage
{
    public const string ConnectionStringKey = "CritterStack:ConnectionString";
    public const string DataPathKey = "CritterStack:DataPath";
    public const string SchemaName = "critterstack";

    /// <summary>The coordination database's file name, under <c>~/.critterstack/coordination</c> by default.</summary>
    public const string DatabaseFileName = "critterstack.db";

    /// <summary>The store's subscription that relays coordination events to Wolverine; its progress is stored under this name.</summary>
    public const string LiveSubscription = "critterstack-live";

    /// <summary>
    /// The coordination database lives beside the rest of critterstack's per-user state:
    /// <c>CritterStack:ConnectionString</c> wins outright; otherwise a <c>critterstack.db</c> file under
    /// <c>CritterStack:DataPath</c> or <c>~/.critterstack/coordination</c> (<see cref="CritterStackHome"/>). A file,
    /// because the whole point of the SQLite default is zero configuration. A store an earlier version wrote under its
    /// earlier names is copied to this one once, before the host starts (<see cref="EarlierStoreMigration"/>).
    /// </summary>
    public static string ResolveConnectionString(IConfiguration configuration)
    {
        if (configuration[ConnectionStringKey] is { Length: > 0 } explicitConnection)
        {
            return explicitConnection;
        }

        var directory = configuration[DataPathKey] ?? CritterStackHome.PathTo(configuration, "coordination");

        Directory.CreateDirectory(directory);
        return $"Data Source={Path.Combine(directory, DatabaseFileName)}";
    }

    /// <summary>
    /// The standalone shape: Fisher on one SQLite file as the host's main store, integrated
    /// with Wolverine, plus the read side over it. Call from inside <c>UseWolverine</c>.
    /// </summary>
    public static WolverineOptions AddCritterStackStore(this WolverineOptions opts, string connectionString)
        => opts.AddCritterStackStore(connectionString, liveUpdates: true);

    /// <summary>
    /// The same, with an embedding model so memory recall gains its semantic leg. See
    /// <see cref="ConfigureProjections"/> for what supplying one turns on, and
    /// <see cref="MemoryVectorProjection"/> for why it needs the async daemon.
    /// </summary>
    public static WolverineOptions AddCritterStackStore(this WolverineOptions opts, string connectionString,
        IEmbeddingProvider embeddings)
        => opts.AddCritterStackStore(connectionString, liveUpdates: true, embeddings);

    /// <summary>
    /// <paramref name="liveUpdates"/> false skips the async daemon and the store→Wolverine
    /// subscription — for the spec suite (dogfood log, 2026-08-31: a between-scenario data reset
    /// deletes the progression table from under a running daemon, which keeps its pre-reset
    /// positions in memory and never records progress again — and Fisher exposes no
    /// IProjectionCoordinator to bounce it with, unlike Marten and Polecat) and for any future
    /// analysis-only mode. Without it the await_* parking and the SignalR status push are dead;
    /// every projection stays correct, because they are all Inline.
    /// </summary>
    public static WolverineOptions AddCritterStackStore(this WolverineOptions opts, string connectionString,
        bool liveUpdates, IEmbeddingProvider? embeddings = null)
    {
        // A SQLite store is one file, and Wolverine's durability for it is a SqliteMessageStore in
        // that same file; Solo is the only mode that makes sense for either (fisher#68).
        opts.Durability.Mode = DurabilityMode.Solo;

        // The chains that take a document contract (IDocumentSessionOperations and friends) get
        // their commit from this; the [WriteModel] chains and Storage.* side effects enrol
        // themselves. One provider is registered, so this cannot hit the "more than one provider
        // matched, silently no-op" trap AutoApplyTransactions has in multi-store hosts.
        opts.Policies.AutoApplyTransactions();

        // Registered so FisherMemorySearch can take it as an optional constructor argument. Without
        // a provider nothing is registered and its parameter stays null, which is lexical-only recall.
        if (embeddings is not null) opts.Services.AddSingleton(embeddings);

        var fisher = opts.Services.AddFisher(store =>
            {
                store.Connection(connectionString);
                store.StoreName = "critterstack";

                // ⚠️ The Event Model this store's projections contribute their View slices to. It has
                // to say "critterstack" for the same reason opts.ServiceName and CritterStack.ProjectedSpecs'
                // [assembly: EventModelName] do: EventModelDiscovery.Assemble groups descriptors BY
                // MODEL NAME before merging slices, so a source naming a different model floats off as
                // a second diagram rather than folding into the real one.
                //
                // Fisher began deriving an Event Model source from the store in 1.7.0 (fisher#251),
                // which made this a FOURTH name that has to agree, and 1.10.0 then defaulted it to the
                // service name (fisher#280) so most hosts need no line at all.
                //
                // That default once read only JasperFxOptions.ServiceName, which a Wolverine host's
                // ServiceName never reached, so it was really the ENTRY ASSEMBLY name: renaming the
                // Wolverine service to "Zebra" without this line split the canvas into [Zebra, critterstack]
                // and failed three specs (fisher#284). Wolverine 6.38.0 writes an explicit ServiceName
                // back (wolverine#4448), so the default would agree now. critterstack still names its model
                // outright: the model's name is part of the wire, and should not move with a service rename.
                store.EventModelName = "critterstack";

                // SQLite has no schemas; Fisher folds this into a table-name prefix
                // (critterstack_fi_events, critterstack_fi_doc_nodeclaim...).
                store.DatabaseSchemaName = SchemaName;
                store.AutoCreateSchemaObjects = AutoCreate.CreateOrUpdate;

                // Casing and enum storage are SCHEMA decisions — changing them later makes
                // existing rows unreadable through their members. Pinned here to the
                // CritterWatch choice so the two tools' stores read alike under a human's eye and
                // through any future migration between them.
                store.ConfigureSerialization(EnumStorage.AsString, Casing.CamelCase);

                // Every stream has a natural string key: "{plan}/{nodeId}", "github/{org/repo#n}",
                // "nuget/{feed}/{package}". Guids would only be an indirection to look up.
                store.Events.StreamIdentity = StreamIdentity.AsString;

                ConfigureProjections(store, embeddings);
            })
            .ApplyAllDatabaseChangesOnStartup();

        if (liveUpdates)
        {
            fisher
                // The async daemon runs the subscription below. Solo is the only daemon mode a
                // SQLite file supports (Fisher refuses HotCold); the projections stay Inline.
                .AddAsyncDaemon(DaemonMode.Solo)
                .IntegrateWithWolverine(integration =>
                {
                    // Same prefix rule as the store: critterstack_wolverine_incoming_envelopes and friends.
                    integration.MessageStorageSchemaName = SchemaName;
                })
                // The store is the coordination bus: every coordination event is relayed to
                // Wolverine as IEvent<T>, and CoordinationChangeHandler pulses the change signal
                // the await_* tools and the status broadcaster wait on. Through the store rather
                // than the recording handler so it fires for events written by anyone — another
                // process, or a replay.
                .PublishEventsToWolverine(LiveSubscription, relay =>
                {
                    foreach (var eventType in CoordinationEvents.All) relay.PublishEvent(eventType);

                    // Memory events ride the same relay but a different signal: they
                    // change no plan's status, so they wake await_memories, not the broadcaster.
                    foreach (var eventType in MemoryEventTypes.Relayed) relay.PublishEvent(eventType);
                });
        }
        else
        {
            fisher.IntegrateWithWolverine(integration =>
            {
                integration.MessageStorageSchemaName = SchemaName;
            });
        }

        // The read side, written to the JasperFx document contract. IntegrateWithWolverine
        // registers IDocumentSessionFactory as the store itself, so this resolves with no store
        // named anywhere near it.
        opts.Services.AddSingleton<SpecEvidenceMemory>();
        opts.Services.AddSingleton<IObservationReader, CritterStackObservationReader>();
        opts.Services.AddSingleton<IPlanReader, CritterStackPlanReader>();
        opts.Services.AddSingleton<IRepositoryReader, CritterStackRepositoryReader>();
        opts.Services.AddSingleton<IMemoryReader, CritterStackMemoryReader>();
        // The one memory read that needs a store feature; the Fisher half lives in this folder.
        opts.Services.AddSingleton<IMemorySearch, FisherMemorySearch>();

        // The machine lock (critterstack#94) and its ~/.critter-gate/LOCK mirror. Registered with the store so every host has them (a heavy
        // gate start reads the lock); the mirror touches a file only for a server that binds with Kestrel, or one told a folder, so an
        // in-process test host never reads or writes this machine's own LOCK.
        opts.Services.AddSingleton(sp => CritterStack.Coordination.MachineLocks.MachineLockMirror.From(
            sp.GetRequiredService<IConfiguration>(), CritterStack.Hosting.DefaultAddress.BindsSockets(sp),
            sp.GetService<ILoggerFactory>()?.CreateLogger<CritterStack.Coordination.MachineLocks.MachineLockMirror>()));
        opts.Services.AddSingleton<CritterStack.Coordination.MachineLocks.MachineLockService>();

        // Hard archive: the seam has no stream delete, so the purge's store half is here.
        opts.Services.AddSingleton<IStreamPurger, FisherStreamPurger>();
        opts.Services.AddSingleton<PlanPurger>();

        // A node's GitHub text, read on demand and kept a minute. The client is resolved per read: it is
        // registered only with a token, and without one the reader says so instead of failing.
        opts.Services.AddSingleton(sp => new CritterStack.Coordination.GitHub.NodeGitHubReader(
            () => sp.GetService<CritterStack.Coordination.GitHub.IGitHubQueryClient>()));

        return opts;
    }

    /// <summary>
    /// The coordination context's projections — what critterstack contributes to whichever store it
    /// lives in. Inline snapshots: the read side loads documents, never replays, and the
    /// documents own their streams so no projection class (and no store type) exists. Inline
    /// rather than Async because the status derivation reads immediately after a poll or a
    /// claim and must not race a daemon. Requires string stream identity.
    /// </summary>
    /// <param name="embeddings">
    ///     Optional. With a provider, memories gain a <see cref="MemoryEmbedding"/> produced
    ///     asynchronously by <see cref="MemoryVectorProjection"/> and recall becomes hybrid. With
    ///     none, nothing about this store changes and recall stays lexical — which is the right
    ///     default, since most deployments have no embedding model and a memory context that needed
    ///     one would be useless to them.
    /// </param>
    public static void ConfigureProjections(StoreOptions store, IEmbeddingProvider? embeddings = null)
    {
        store.Projections.Snapshot<PlanRecord>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<RepositoryRecord>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<NodeClaim>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<MachineSlots>(SnapshotLifecycle.Inline);
        // The machine lock (critterstack#94): one stream, machine/lock.
        store.Projections.Snapshot<CritterStack.Coordination.MachineLocks.MachineLock>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<GitHubIssueState>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<PackageFeedState>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<PackagePinState>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<BobcatRunsState>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<CritterStack.Coordination.Gates.GateEvidence>(SnapshotLifecycle.Inline);
        // A review node's findings and the decisions on them.
        store.Projections.Snapshot<CritterStack.Coordination.Reviews.ReviewRecord>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<SpecEvidenceState>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<AgentSessionState>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<AgentDeclaration>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<SessionJournal>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<PublishBaseline>(SnapshotLifecycle.Inline);
        // A supervisor's asserted observations and the sweeps' verdicts on them (critterstack#8).
        store.Projections.Snapshot<CritterStack.Coordination.Supervisor.AssertedObservation>(SnapshotLifecycle.Inline);
        store.Projections.Snapshot<MemoryRecord>(SnapshotLifecycle.Inline);
        // A script's or an agent's named, nested steps (critterstack#51).
        store.Projections.Snapshot<CritterStack.Coordination.Progress.ProgressRecord>(SnapshotLifecycle.Inline);
        // A node's merge-when-green request, and what critterstack did about it (critterstack#39).
        store.Projections.Snapshot<CritterStack.Coordination.Merging.MergeRequestRecord>(SnapshotLifecycle.Inline);

        // The memory recall index: FTS5 over title, body and the space-joined tags.
        // Declared here rather than with [FullTextIndex] on the record because the attribute is
        // a store type, and the record lives outside Persistence/. FisherMemorySearch ranks over
        // it with weights in THIS declaration order — Title, Body, TagsText.
        store.Schema.For<MemoryRecord>().FullTextIndex(x => x.Title, x => x.Body, x => x.TagsText);

        if (embeddings is null) return;

        // The semantic half of recall. Declared only when there is a model to fill it: the vector
        // index pins a dimension count, and a column declared at one model's width is wrong for
        // every other — so an unused declaration is not merely idle, it is a schema decision taken
        // without the information needed to take it.
        store.Schema.For<MemoryEmbedding>().VectorIndex(x => x.Embedding, embeddings.Dimensions);

        // Async, not Inline. Embedding is a network call and an inline projection runs inside
        // SaveChangesAsync, which on SQLite means holding the file's single write lock open across
        // an HTTP round trip. The cost is that a new memory is recallable lexically at once and
        // semantically once the daemon catches up; see MemoryVectorProjection.
        store.Projections.Add(new MemoryVectorProjection(embeddings), ProjectionLifecycle.Async);
    }
}
