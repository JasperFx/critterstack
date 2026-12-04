using Bobcat;
using Bobcat.CritterStack;
using Bobcat.Engine;
using JasperFx.Events;
using Wolverine.Tracking;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The store vocabulary for a projected spec: arrange a stream's history, send one command through
/// the real bus, and assert what it appended. It is the half of Bobcat's CritterStack grammar these
/// specs used when they were code-first, rebuilt as <c>[BobcatStep]</c> helpers so every test that
/// calls one renders that step — nested under the test's own <c>// Given</c> sentence, with its own
/// timing and verdict.
/// </summary>
/// <remarks>
/// <para>
/// Non-generic on purpose: an interceptor cannot be generated for a generic helper, so the aggregate
/// is a <see cref="Type"/> argument (bobcat#339), and a <c>Type</c> renders as its short name.
/// </para>
/// <para>
/// The capture rule is Bobcat's: the stream the last <c>Given</c> named is the scenario's stream,
/// and an act's events are what it appended THERE. Measured as a length diff over the stream rather
/// than by watching the bus, so an event appended by any path the command takes counts.
/// </para>
/// </remarks>
public abstract class StoreSpec(SpecHost spec) : HostedSpec(spec)
{
    private Type? _aggregate;
    private string? _streamKey;
    private IReadOnlyList<IEvent> _lastEvents = [];

    private IEventStore store => Host.Services.EventStore();

    [BobcatStep("{aggregate} \"{key}\" has no events", Keyword = "Given")]
    public Task GivenNoEvents(Type aggregate, string key) => GivenEvents(aggregate, key);

    [BobcatStep("{aggregate} \"{key}\" has already recorded {events}", Keyword = "Given")]
    public async Task GivenEvents(Type aggregate, string key, params object[] events)
    {
        _aggregate = aggregate;
        _streamKey = key;
        if (events.Length > 0) await EventStoreAuthoring.AppendAsync(store, aggregate, key, events);
    }

    [BobcatStep("{command} is received", Keyword = "When")]
    public Task WhenReceived(object command) => Act(() => Host.InvokeMessageAndWaitAsync(command));

    /// <summary>
    /// Run any act and capture what it appended to the scenario's stream — the bracket every act
    /// shares, so a derived spec's own act (one that needs the handler's reply) feeds the same
    /// assertions.
    /// </summary>
    protected async Task<T> Act<T>(Func<Task<T>> act)
    {
        var key = _streamKey ?? throw new InvalidOperationException(
            "No stream to watch — a Given naming the scenario's stream has to run before the act.");

        var before = (await EventStores.FetchStreamAsync(store, key)).Count;
        var result = await act();
        _lastEvents = (await EventStores.FetchStreamAsync(store, key)).Skip(before).ToList();
        return result;
    }

    [BobcatStep("{event} is emitted", Keyword = "Then")]
    public void ThenEventIsEmitted(Type @event)
    {
        if (!_lastEvents.Any(e => e.Data.GetType() == @event))
            throw new SpecAssertionException(
                $"Expected a {@event.Name} event on {_aggregate?.Name} \"{_streamKey}\", but the act appended: {describe()}");
    }

    [BobcatStep("no events are emitted", Keyword = "Then")]
    public void ThenNoEvents()
    {
        if (_lastEvents.Count > 0)
            throw new SpecAssertionException($"Expected no events, but the act appended: {describe()}");
    }

    /// <summary>
    /// A clean refusal: the act ran, nothing threw, nothing was appended. Reason-less, as Bobcat's own
    /// is — a spec that cares about the reason asserts on the reply.
    /// </summary>
    [BobcatStep("the command is refused", Keyword = "Then")]
    public void ThenCommandRefused()
    {
        if (_lastEvents.Count > 0)
            throw new SpecAssertionException($"Expected the command to be refused, but it appended: {describe()}");
    }

    /// <summary>A projected document, read through the store-agnostic seam.</summary>
    protected async Task<T> Document<T>(string id) where T : class
        => await EventStoreAuthoring.LoadDocumentAsync<T>(store, id)
           ?? throw new SpecAssertionException($"No {typeof(T).Name} document '{id}'.");

    private string describe()
        => _lastEvents.Count == 0 ? "nothing" : string.Join(", ", _lastEvents.Select(e => e.Data.GetType().Name));
}
