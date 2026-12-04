namespace Capsule.Tests;

// The process's allocation estimate counts every thread: a test asserting on it cannot run beside
// others that allocate. A test measuring its own thread reads its own counter and runs in parallel.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessAllocationCollection
{
    internal const string Name = "process-allocation";
}
