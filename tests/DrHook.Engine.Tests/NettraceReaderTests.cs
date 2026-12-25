// NettraceReader against TraceEvent, on the same bytes: a session of GC events on the test process itself. CI-safe, no
// debuggee and no dbgshim.
//
// TraceEvent is the reference for what a trace says; the engine has a reader of its own because TraceEvent keeps the newest
// events until later ones arrive, which at a debugger's stop never happens (probe 133). Given the whole trace, both must
// give the same events.

using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using SkyOmega.DrHook.Engine.Monitoring;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

[Collection(nameof(NettraceReaderTests))]
public sealed class NettraceReaderTests
{
    [Fact]
    public async Task ReadBlock_GivesTheEventsTraceEventGives_WithTheirPayloads()
    {
        using var trace = new MemoryStream();
        using (EventPipeSession session = new DiagnosticsClient(Environment.ProcessId).StartEventPipeSession(
            new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x1), requestRundown: false, circularBufferMB: 4))
        {
            Task copied = session.EventStream.CopyToAsync(trace, TestContext.Current.CancellationToken);
            new DiagnosticsClient(Environment.ProcessId).GetProcessEnvironment(); // once this is answered the session is in force (finding 158)
            for (int n = 0; n < 5; n++) GC.Collect(n % 3);
            session.Stop();
            await copied;
        }
        byte[] bytes = trace.ToArray();

        var expected = new List<(string, int, string)>();
        using (var source = new EventPipeEventSource(new MemoryStream(bytes)))
        {
            source.AllEvents += e =>
            {
                if (e.ProviderGuid == new Guid("e13c0d23-ccbc-4e12-931b-d9cc2eee27e4")) expected.Add(("Microsoft-Windows-DotNETRuntime", (int)e.ID, Convert.ToHexString(e.EventData())));
            };
            source.Process();
        }
        var reader = new NettraceReader(new MemoryStream(bytes));
        var read = new List<NettraceEvent>();
        while (reader.ReadBlock(read)) { }

        var actual = read.Where(e => e.Provider == "Microsoft-Windows-DotNETRuntime").OrderBy(e => e.Timestamp)
            .Select(e => (e.Provider, e.EventId, Convert.ToHexString(e.Payload.Span))).ToList();
        Assert.Equal(System.Diagnostics.Stopwatch.Frequency, reader.Frequency);
        Assert.True(expected.Count(e => e.Item2 == 1) >= 5, $"TraceEvent read {expected.Count} events, {expected.Count(e => e.Item2 == 1)} of them the start of a collection; {reader.EventsLost} were lost; "
            + $"by id: {string.Join(", ", expected.GroupBy(e => e.Item2).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}"))}");
        Assert.Equal(expected.Order(), actual.Order());
    }

    [Fact]
    public void ReadBlock_OnAStreamThatIsNoTrace_SaysSo()
    {
        var reader = new NettraceReader(new MemoryStream("not a trace at all, only text"u8.ToArray()));

        var thrown = Assert.Throws<InvalidDataException>(() => reader.ReadBlock([]));
        Assert.Contains("Nettrace", thrown.Message);
    }

    [Fact]
    public void ReadBlock_OnATraceThatEndsInsideAnObject_IsAtTheEndOfTheStream()
    {
        byte[] start = [.. "Nettrace"u8, 20, 0, 0, 0, .. "!FastSerialization.1"u8, 5, 5, 1, 4, 0];
        var reader = new NettraceReader(new MemoryStream(start));

        Assert.Throws<EndOfStreamException>(() => reader.ReadBlock([]));
    }
}
