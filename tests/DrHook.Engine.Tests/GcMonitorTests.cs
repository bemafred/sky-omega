// GcMonitor and its reader on the test process itself, when the process collects faster than its events can be sent: CI-safe, no
// debuggee and no dbgshim. The monitor beside a debug session is GcMonitorTest's, in the integration tests.
//
// They run alone: a tight loop of collections stops every other test's threads thousands of times a second.

using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using SkyOmega.DrHook.Engine.Monitoring;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

[CollectionDefinition(nameof(GcMonitorTests), DisableParallelization = true)]
[Collection(nameof(GcMonitorTests))]
public sealed class GcMonitorTests
{
    [Fact]
    public void ATightLoopOfCollections_IsCountedWhole_OrSaidToBeIncomplete()
    {
        using GcMonitor? monitor = GcMonitor.TryOpen(Environment.ProcessId, TimeSpan.FromSeconds(30), out string? whyNot);
        Assert.True(monitor is not null, whyNot);

        int before = GC.CollectionCount(0);
        for (int n = 0; n < 2_000; n++) GC.Collect(0);
        int ran = GC.CollectionCount(0) - before;
        monitor.Dispose(); // the runtime sends what is left, and the monitor reads it

        GcSummary summary = monitor.SummarizeAtTheEnd(TimeSpan.Zero);
        // On a loaded machine the monitor's thread, which these collections stop too, may not keep up even with its full buffer.
        Assert.True(summary.Gen0 >= ran || summary.EventsLost > 0 || summary.EndMissing,
            $"{summary.Gen0} of {ran} collections were counted, and nothing is said to be missing");
        TestContext.Current.TestOutputHelper?.WriteLine($"{summary.Gen0} of {ran}, {summary.EventsLost} lost, end missing: {summary.EndMissing}");
    }

    [Fact]
    public void ABufferTooSmallForTheCollections_IsSaid_AndTheNextSummaryStartsAtNone()
    {
        using GcMonitor? monitor = GcMonitor.TryOpen(Environment.ProcessId, TimeSpan.FromSeconds(30), bufferMB: 1, out string? whyNot);
        Assert.True(monitor is not null, whyNot);

        int before = GC.CollectionCount(0);
        for (int n = 0; n < 2_000; n++) GC.Collect(0);
        int ran = GC.CollectionCount(0) - before;
        monitor.Dispose();

        GcSummary summary = monitor.SummarizeAtTheEnd(TimeSpan.Zero);
        Assert.True(summary.Gen0 < ran, $"All {ran} collections were counted, so nothing was lost to tell of");
        Assert.True(summary.EventsLost > 0, $"{summary.Gen0} of {ran} collections were counted, and no event is said to be lost");
        Assert.Equal(0, monitor.Summarize(null).EventsLost);
    }

    [Fact]
    public async Task EventsLost_IsWhatTheRuntimeCouldNotKeep_AndNothingWhenItKeptAll()
    {
        // Two sessions of the same collections: one with a buffer that a tight loop of them overfills, one with room for all.
        using var small = new MemoryStream();
        using var large = new MemoryStream();
        var client = new DiagnosticsClient(Environment.ProcessId);
        EventPipeProvider[] collections = [new("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x1)];
        int ran;
        // The roomy session opens first and closes last, so it has every event the other could have had.
        using (EventPipeSession roomy = client.StartEventPipeSession(collections, requestRundown: false, circularBufferMB: 256))
        using (EventPipeSession overfilled = client.StartEventPipeSession(collections, requestRundown: false, circularBufferMB: 1))
        {
            Task copiedSmall = overfilled.EventStream.CopyToAsync(small, TestContext.Current.CancellationToken);
            Task copiedLarge = roomy.EventStream.CopyToAsync(large, TestContext.Current.CancellationToken);
            int before = GC.CollectionCount(0);
            for (int n = 0; n < 2_000; n++) GC.Collect(0);
            ran = GC.CollectionCount(0) - before;
            overfilled.Stop();
            roomy.Stop();
            await Task.WhenAll(copiedSmall, copiedLarge);
        }

        var smallReader = new NettraceReader(new MemoryStream(small.ToArray()));
        var smallEvents = new List<NettraceEvent>();
        while (smallReader.ReadBlock(smallEvents)) { }
        var largeReader = new NettraceReader(new MemoryStream(large.ToArray()));
        var largeEvents = new List<NettraceEvent>();
        while (largeReader.ReadBlock(largeEvents)) { }

        Assert.True(largeEvents.Count(e => e.EventId == 1) >= ran, $"{largeEvents.Count(e => e.EventId == 1)} starts were read of {ran} collections");
        Assert.Equal(0, largeReader.EventsLost);
        Assert.True(smallEvents.Count(e => e.EventId == 1) < ran, $"The small buffer held all {ran} collections, so nothing was lost to count");
        using var source = new EventPipeEventSource(new MemoryStream(small.ToArray()));
        source.Process();
        // TraceEvent begins a thread's count at the first of its events that came, so it leaves out what the thread lost before
        // that. This reader has them, and what it read and counted lost is never more than there was.
        Assert.True(smallReader.EventsLost >= source.EventsLost, $"{smallReader.EventsLost} counted lost, and TraceEvent counts {source.EventsLost}");
        Assert.True(smallEvents.Count + smallReader.EventsLost <= largeEvents.Count,
            $"{smallEvents.Count} events read and {smallReader.EventsLost} counted lost (TraceEvent: {source.EventsLost}), of {largeEvents.Count} written");
        TestContext.Current.TestOutputHelper?.WriteLine($"read {smallEvents.Count}, lost {smallReader.EventsLost}, TraceEvent {source.EventsLost}, written {largeEvents.Count}");
    }
}
