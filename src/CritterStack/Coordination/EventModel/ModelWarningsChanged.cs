using Wolverine;

namespace CritterStack.Coordination.EventModel;

/// <summary>
/// A tool's warnings report was pushed, or a person dismissed or restored a warning. Broadcast on the hub like
/// <see cref="EventModelChanged"/> (wire type <c>model_warnings_changed</c>), so the Event Model page and a plan's slice
/// cards re-fetch. It carries the source, not the warnings: the page's GET is the one definition of how they load.
/// </summary>
public record ModelWarningsChanged(string Source) : WebSocketMessage;
