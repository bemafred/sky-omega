// GcMonitor and its reader on the test process itself, when the process collects faster than its events can be sent: CI-safe, no
// debuggee and no dbgshim. The monitor beside a debug session is GcMonitorTest's, in the integration tests.
//
// They run alone: a tight loop of collections stops every other test's threads thousands of times a second.

using System.Diagnostics;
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

    // A summary at a stop waits for the events from before it. Here it does not wait, so a collection's events come after it, unless they were sent just then.
    [Fact]
    public void ACollectionWhoseEventsComeAfterItsStopsSummary_IsInTheNext_AndSaidToBeLate()
    {
        using GcMonitor? monitor = GcMonitor.TryOpen(Environment.ProcessId, TimeSpan.FromSeconds(30), out string? whyNot);
        Assert.True(monitor is not null, whyNot);

        int late = 0;
        for (int round = 1; late == 0 && round <= 100; round++)
        {
            int before = GC.CollectionCount(0);
            GC.Collect(0);
            int ran = GC.CollectionCount(0) - before;
            GcSummary atTheStop = monitor.Summarize(Stopwatch.GetTimestamp(), arrival: TimeSpan.Zero);
            int told = atTheStop.Gen0;
            var waited = Stopwatch.StartNew();
            while (told < ran && waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                Thread.Sleep(20); // time: asks again
                GcSummary next = monitor.Summarize(null);
                told += next.Gen0;
                late += next.Late;
            }
            Assert.True(told >= ran, $"{told} of {ran} collections were told");
            Assert.True(late >= ran - atTheStop.Gen0, $"{ran - atTheStop.Gen0} collections came after their stop's summary, and {late} are said to be late");
        }
        Assert.True(late > 0, "In 100 rounds every collection's events came at once, so nothing was late to tell of.");
    }

    [Fact]
    public void ABufferTooSmallForTheCollections_IsSaid_AndTheNextSummaryStartsAtNone()
    {
        using GcMonitor? monitor = GcMonitor.TryOpen(Environment.ProcessId, TimeSpan.FromSeconds(30), bufferMB: 1, out string? whyNot);
        Assert.True(monitor is not null, whyNot);

        // How many collections overfill the buffer depends on how fast this machine sends them on: 2,000 were not always enough.
        int before = GC.CollectionCount(0), counted = 0;
        long lost = 0;
        var ran = Stopwatch.StartNew();
        for (int burst = 2_000; lost == 0 && ran.Elapsed < TimeSpan.FromSeconds(60); burst *= 2)
        {
            for (int n = 0; n < burst; n++) GC.Collect(0);
            Thread.Sleep(GcMonitor.BatchArrival); // time: asks again, once the monitor's reader, which the collections stop too, has had time to read what was sent
            GcSummary sofar = monitor.Summarize(null);
            (counted, lost) = (counted + sofar.Gen0, lost + sofar.EventsLost);
        }
        int collected = GC.CollectionCount(0) - before;
        monitor.Dispose();

        GcSummary summary = monitor.SummarizeAtTheEnd(TimeSpan.Zero);
        (counted, lost) = (counted + summary.Gen0, lost + summary.EventsLost);
        Assert.True(lost > 0, $"{counted} of {collected} collections were counted in {ran.Elapsed.TotalSeconds:F0} s, and no event is said to be lost");
        Assert.True(counted < collected, $"All {collected} collections were counted, and {lost} events are said to be lost");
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
            client.GetProcessEnvironment(); // once this is answered both sessions are in force (finding 158)
            Task copiedLarge = roomy.EventStream.CopyToAsync(large, TestContext.Current.CancellationToken);
            int before = GC.CollectionCount(0);
            for (int n = 0; n < 2_000; n++) GC.Collect(0);
            ran = GC.CollectionCount(0) - before;
            // Read only now, so that the small buffer could not be emptied meanwhile, however fast this machine is.
            Task copiedSmall = overfilled.EventStream.CopyToAsync(small, TestContext.Current.CancellationToken);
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
