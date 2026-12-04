namespace CritterStack.Coordination.Plans;

/// <summary>
/// The one write the JasperFx.Events seam has no spelling for: deleting streams and every event in
/// them. The seam can archive a stream and compact one; Fisher can tombstone one, and
/// Marten has no public equivalent. So this is a critterstack seam with the Fisher half in
/// <c>Persistence/</c>, the same shape as <see cref="Memories.IMemorySearch"/>.
/// </summary>
public interface IStreamPurger
{
    /// <summary>Hard-delete these streams and their events, in one commit. A key with no stream is
    /// not an error: a purge that stopped halfway is finished by running it again.</summary>
    Task PurgeAsync(IReadOnlyList<string> streamKeys, CancellationToken ct);
}
