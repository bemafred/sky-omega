using SkyOmega.DrHook.Engine.Observation;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

/// <summary>The test takes every thread of the pool, which the other tests of this process wait on too, so it runs while no
/// other test does.</summary>
[CollectionDefinition(nameof(ProcessInspectorStarvedTests), DisableParallelization = true)]
[Collection(nameof(ProcessInspectorStarvedTests))]
public sealed class ProcessInspectorStarvedTests
{
    // The listing does not wait for the thread pool. On it, 16 blocked threads of 8 processors gave an empty list after 2 s.
    [Fact]
    public async Task ListDotnetProcesses_WithEveryPoolThreadBlocked_IncludesSelf()
    {
        using var release = new ManualResetEventSlim();
        // Far more than the pool grows by in the listing's 2 s, and in the queue every pool thread takes from first.
        Task[] blocked = [.. Enumerable.Range(0, 1000).Select(_ => Task.Factory.StartNew(() => release.Wait(TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken, TaskCreationOptions.PreferFairness, TaskScheduler.Default))];
        try
        {
            // Asked from a thread of its own: when one of the pool's waits, as this test's would, the pool adds another at once.
            IReadOnlyList<DotnetProcess> processes = await Task.Factory.StartNew(ProcessInspector.ListDotnetProcesses,
                TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.Contains(processes, p => p.Pid == Environment.ProcessId);
        }
        finally { release.Set(); await Task.WhenAll(blocked); }
    }
}
