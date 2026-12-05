using System.Text.Json;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Repositories;
using JasperFx.Events.EventModeling;

namespace CritterStack.Coordination.EventModel;

/// <summary>
/// critterstack publishes its own Event Model half at start-up (critterstack#71). It is both the application the "critterstack" model is
/// about and the console that model is pushed to, so the application's half (source <c>default</c>: its handlers, events and
/// aggregates) is put into its own <see cref="EventModelStore"/> from what the process already has, the same host sources
/// <c>EventModelSpecs</c> assembles from minus the spec assembly's half. Before this the model held only the spec run's half and
/// twelve of its fifteen slices were blank columns.
/// </summary>
/// <remarks>
/// A half that has not changed is not written again, so a restart makes no new push time and no stale flag. Only a start that serves
/// with Kestrel publishes (Program.cs); a test host, <c>codegen</c> and <c>describe</c> never do.
/// </remarks>
public static class OwnEventModel
{
    /// <summary>The model critterstack's code declares (<c>[assembly: EventModelName("critterstack")]</c>).</summary>
    public const string ModelName = "critterstack";

    public const string Repository = "JasperFx/critterstack";

    /// <summary>The application's half from the host's own sources, as the console's wire JSON, or null when they assemble no "critterstack".</summary>
    public static async Task<string?> AssembleAsync(IServiceProvider services, CancellationToken ct)
    {
        var discovered = await EventModelDiscovery.DiscoverAsync(services, ct);
        var model = EventModelDiscovery.Assemble(discovered).FirstOrDefault(x => x.Name == ModelName);
        if (model is null) return null;

        // Bobcat.Ui's slices are Bobcat's (critterstack#74): its runner handlers and console endpoints are composed into this host, and
        // its own model is Bobcat's to publish. Every slice whose handler or endpoint is a type of the composed console's assembly is
        // left out of critterstack's half.
        var console = typeof(global::Bobcat.Ui.ConsoleComposition).Assembly;
        var consoleName = console.GetName().Name;
        var consoleTypes = console.GetTypes().Select(x => x.FullName).Where(x => x is not null).ToHashSet(StringComparer.Ordinal);
        bool isConsoles(JasperFx.Descriptors.TypeDescriptor? handler)
            => handler is not null && (handler.AssemblyName == consoleName || (handler.FullName is { } full && consoleTypes.Contains(full)));
        var own = model with { Slices = model.Slices.Where(x => !isConsoles(x.HandlerType)).ToList() };
        return JsonSerializer.Serialize(own, EventModelStore.Wire);
    }

    /// <summary>
    /// Store <paramref name="json"/> as the model's <c>default</c> half unless the stored one is the same descriptor. Returns whether it
    /// wrote. <paramref name="dataPath"/> is the store's folder, where the stored half is read back to compare.
    /// </summary>
    public static bool Publish(EventModelStore store, string dataPath, string json, EventModelPushOrigin? origin)
    {
        if (normalized(json) is not { } fresh) return false;
        if (storedHalf(dataPath) is { } stored && normalized(stored) == fresh) return false;
        return store.TryStore(json, EventModelStore.DefaultSource, origin) is null;
    }

    /// <summary>Where the half says it came from: critterstack's repository, and the checkout it runs from when that is one of its own.</summary>
    public static EventModelPushOrigin? OriginOf(IRepositoryIdentity identity, string baseDirectory)
    {
        var root = GitRemotes.FindRoot(baseDirectory);
        var fromCheckout = root is not null && string.Equals(identity.SlugFor(root), Repository, StringComparison.OrdinalIgnoreCase);
        return EventModelPushOrigin.From(fromCheckout ? root : null, Repository, null);
    }

    /// <summary>The descriptor as a stored copy would read, so a stored half and a fresh one compare whatever their spacing.</summary>
    private static string? normalized(string json)
    {
        try
        {
            var descriptor = JsonSerializer.Deserialize<EventModelDescriptor>(json, EventModelStore.Wire);
            return descriptor is null ? null : JsonSerializer.Serialize(descriptor, EventModelStore.Wire);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The stored <c>default</c> half of the model, found by the name inside it (Bobcat's folder name for a model is its own).</summary>
    private static string? storedHalf(string dataPath)
    {
        var models = Path.Combine(dataPath, EventModelStore.ModelsFolder);
        if (!Directory.Exists(models)) return null;

        foreach (var folder in Directory.EnumerateDirectories(models))
        {
            var file = Path.Combine(folder, "event-model.json");
            if (!File.Exists(file)) continue;
            var text = File.ReadAllText(file);
            try
            {
                if (JsonSerializer.Deserialize<EventModelDescriptor>(text, EventModelStore.Wire)?.Name == ModelName) return text;
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }
}

/// <summary>Publishes critterstack's own half once the host has started (its chains are built then).</summary>
public sealed class OwnEventModelPublisher(IServiceProvider services, EventModelStore store, global::Bobcat.Ui.Runs.MonitorRunRegistry runs,
    IRepositoryIdentity identity, IHostApplicationLifetime lifetime, ILogger<OwnEventModelPublisher> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lifetime.ApplicationStarted.Register(() => _ = Task.Run(publishAsync));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task publishAsync()
    {
        // An in-process test server binds nothing and must never write to this machine's store: only a Kestrel server publishes.
        if (!CritterStack.Hosting.DefaultAddress.BindsSockets(services)) return;

        try
        {
            // The model as an earlier version named it goes, once (critterstack#72): the halves below replace it.
            if (CritterStack.Persistence.EarlierStoreMigration.ForgetEarlierModel(store) is > 0 and var forgotten)
                logger.LogInformation("Removed {Count} Event Model halves stored under critterstack's earlier model name", forgotten);

            var json = await OwnEventModel.AssembleAsync(services, lifetime.ApplicationStopping);
            if (json is null) return;
            if (OwnEventModel.Publish(store, runs.DataPath, json, OwnEventModel.OriginOf(identity, AppContext.BaseDirectory)))
                logger.LogInformation("Published critterstack's own Event Model half to its console");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Never stops the server: the model page just keeps what it had.
            logger.LogWarning(e, "Could not publish critterstack's own Event Model half");
        }
    }
}
