// The store-agnostic document contracts (jasperfx#647) — IDocumentSessionFactory,
// IDocumentReadOperations, IDocumentWriteOperations, IDocumentSessionOperations and the async
// LINQ terminals. This is the ONLY global using the store discipline allows: shared source binds
// to these, and never to a store's own session types. The Fisher namespace is file-level in
// Persistence/ and nowhere else — see Persistence/CritterStackStorage.cs and StoreDisciplineTests.
global using JasperFx.Events.Documents;
