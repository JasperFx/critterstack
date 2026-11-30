using Bobcat;
using Stoat.ProjectedSpecs;

// The Event Model these specs contribute slices to. Descriptors merge BY MODEL NAME, and the
// Wolverine-derived model is named for the service — "Stoat", pinned in Program.cs — so without
// this the generated BobcatEventModelSource would name its model "Stoat.ProjectedSpecs" and the
// bound slices could never fold onto the chains they describe (the bobcat#172 lesson).
[assembly: EventModelName("Stoat")]

// One booted host for the whole assembly, reset before every test — the shape the old Stoat.Specs
// runner gave its scenarios. Sharing it is what makes serial execution mandatory: two tests
// resetting one store under each other is the parallel-agents-on-one-database failure in miniature.
[assembly: AssemblyFixture(typeof(SpecHost))]
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
