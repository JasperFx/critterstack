using JasperFx;
using JasperFx.Events.Vectors;
using Marten;
using Marten.PgVector;
using Microsoft.Extensions.DependencyInjection;
using Stoat.Coordination.Memories;
using Weasel.Core;

namespace Stoat.Marten;

/// <summary>
///     Registers the Postgres memory tier: a Marten store holding
///     <see cref="MemorySearchDocument" />, with the two indexes its search actually needs.
/// </summary>
/// <remarks>
///     <para>
///         <b>A sibling, not a replacement.</b> Fisher stays the store of record — the event streams,
///         the plans, the claims and the projections are all its. What this registers is a search index
///         over memories, bound to <see cref="IMemorySearch" />, so no handler and no tool learns which
///         backend answered.
///     </para>
///     <para>
///         ⚠️ <b>Registered as an ANCILLARY Marten store under <see cref="IStoatMemoryStore" />.</b> A
///         plain <c>AddMarten</c> would put <c>IDocumentStore</c> in the container, where Stoat's own
///         Fisher <c>IDocumentSessionFactory</c> registrations already live and where a future Marten
///         use would collide with it. The marker keeps this store reachable by exactly one name.
///     </para>
/// </remarks>
public static class StoatMartenStorage
{
    /// <summary>The dimensions the vector index is declared at.</summary>
    /// <remarks>
    ///     Taken from the embedding provider rather than hardcoded, because the length is part of the
    ///     indexed expression: an index at the wrong length is created without error and then serves
    ///     nothing. Without a provider no vector index is declared at all, which is correct — there
    ///     would be no embeddings to index.
    /// </remarks>
    public static IServiceCollection AddStoatMartenMemory(
        this IServiceCollection services,
        string connectionString,
        IEmbeddingProvider? embeddings = null,
        string schemaName = "stoat_memory")
    {
        services.AddMartenStore<IStoatMemoryStore>(opts =>
        {
            opts.Connection(connectionString);
            opts.DatabaseSchemaName = schemaName;
            opts.AutoCreateSchemaObjects = AutoCreate.CreateOrUpdate;

            opts.UsePgVector();

            // The lexical leg. Marten's default full-text index covers the whole data column, so the
            // nested record's title, body and tags are all reachable with nothing declared per field.
            opts.Schema.For<MemorySearchDocument>().FullTextIndex();

            if (embeddings is not null)
            {
                opts.VectorIndex<MemorySearchDocument>(x => x.Embedding, embeddings.Dimensions);
            }
        });

        services.AddSingleton<IMemorySearch>(sp => new MartenMemorySearch(
            sp.GetRequiredService<IStoatMemoryStore>(), embeddings));

        return services;
    }
}

/// <summary>
///     The marker the Postgres memory store is registered under — see
///     <see cref="StoatMartenStorage.AddStoatMartenMemory" /> for why it is ancillary.
/// </summary>
public interface IStoatMemoryStore: IDocumentStore;
