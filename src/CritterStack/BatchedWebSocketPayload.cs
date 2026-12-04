using Wolverine;

namespace CritterStack;

/// <summary>
/// Marker for anything critterstack pushes to the browser — plan status changes, node transitions,
/// claim events. Deliberately a critterstack-owned base rather than Bobcat's <c>MonitorEvent</c>:
/// critterstack holds no reference to Bobcat, and its live wire carries coordination facts, not test
/// run facts. Bobcat's run events reach a critterstack watcher only as *observations*, folded by
/// <see cref="Coordination.Bobcat.BobcatPoller"/> into node status.
/// </summary>
public abstract record CritterStackEvent;

/// <summary>
/// One event wrapped in the same {type, data} envelope shape the frontend's relayToStore
/// dispatcher already switches on, so unwrapping a batch is just re-dispatching each item.
/// Type is the event's snake_case Wolverine message name. Data is typed <c>object</c> on
/// purpose (CritterWatch's choice): System.Text.Json serializes the DECLARED type, and the
/// declared <see cref="CritterStackEvent"/> base has no members — typed as the base, every event
/// would go over the wire as <c>{}</c>.
/// </summary>
public record BatchedWebSocketItem(string Type, object Data);

/// <summary>
/// Carries every event flushed in one accumulator tick to the browser as a single SignalR
/// frame — CritterWatch's SignalRBatchAccumulator envelope, lifted. Deriving from
/// WebSocketMessage does double duty: the publish rule in Program.cs routes it to the hub, and
/// Wolverine's WebSocketMessage naming makes the wire type "batched_web_socket_payload" with
/// no attribute. No loop risk: nothing publishes back into the accumulator.
/// </summary>
public record BatchedWebSocketPayload(BatchedWebSocketItem[] Items) : WebSocketMessage;
