// The monitor beside a debug session (ADR-019): an EventPipe session of the target's GC events, read as they come and
// summarized for each reply.
//
// It has two uses. It tells what the target's collections did between two replies, which at a stop only a func-eval could
// (finding 128). And its events shorten a stall that every .NET debugger brings on when a thread starts as the runtime
// suspends for a collection (findings 129 to 131), so it has to be open before the target starts threads: at a launch
// while dbgshim holds the runtime at its start, at an attach before the debugger attaches.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using SkyOmega.DrHook.Engine.Diagnostics;

namespace SkyOmega.DrHook.Engine.Monitoring;

/// <summary>An open session of a target's GC events. <see cref="Summarize"/> gives what they show since it was last
/// asked. Disposed after the debugger has let go of the target: the runtime does not answer while it is held.</summary>
public sealed class GcMonitor : IDisposable
{
    private const string RuntimeProvider = "Microsoft-Windows-DotNETRuntime";
    private const long GcKeyword = 0x1;
    private const int GCStart = 1, GCEnd = 2, GCRestartEnd = 3, GCHeapStats = 4, GCRestartBegin = 7, GCSuspendEnd = 8, GCSuspendBegin = 9;
    private const uint SuspendForGC = 1, SuspendForGCPrep = 6, BackgroundCollection = 1;

    // The most the target's runtime sets aside for events not yet sent; it takes the memory as events come and frees it when they
    // are sent. A batch leaves every 100 ms. 4 MB, the size until 2026-12-25, was too little: a target that collected in a tight
    // loop, 18,768 times in 2 s, kept 1,270 of the collections' starts, and all of them with 64 MB (probe 156). A target can
    // still write more than this, and what it loses is counted (GcSummary.EventsLost).
    private const int BufferMB = 64;

    /// <summary>The runtime sends its events in batches, also while a debugger holds the target, and sleeps 100 ms between two
    /// (ep-session.c, streaming_thread). On Windows that sleep takes up to 180 ms. This long after a stop, the events from
    /// before it have been read: in 900 stops on macOS, Linux and Windows, all three busy, the latest came after 249 ms
    /// (finding 133). One that comes later still is in the next summary, which says so (<see cref="GcSummary.Late"/>).</summary>
    public static readonly TimeSpan BatchArrival = TimeSpan.FromMilliseconds(300);

    // Events this much older than the newest have their place: every event before a batch's cut-off is in that batch.
    private static readonly long SettledTicks = Stopwatch.Frequency;

    private static readonly TimeSpan StopBound = TimeSpan.FromSeconds(2);

    private readonly int _processId;
    private readonly EventPipeSession _session;
    private readonly Thread _reader;
    private readonly Lock _lock = new();

    // Under _lock: the events read and not yet counted, and the counts since the last summary.
    private readonly List<(NettraceEvent Event, long Order)> _pending = [];
    private long _order;
    private int _gen0, _gen1, _gen2, _delayed, _late;
    private long _toldUpTo;             // the last stop that a summary was given for: a collection from before it that is counted now was not in that one
    private long _restarts, _restartsNow, _lost;
    private double _pauseMs, _longestPauseMs;
    private long? _heapBytes;
    private uint? _background;          // the number of the background collection that runs now
    private long _suspendingSince;      // the open suspension's begin, 0 when none is open
    private bool _suspended;            // that suspension has ended: the threads are held and the collection runs
    private string? _ended;
    private bool _whole;                // the trace was read to the mark that the runtime writes at its end

    private GcMonitor(int processId, EventPipeSession session)
    {
        _processId = processId;
        _session = session;
        _reader = new Thread(Read) { IsBackground = true, Name = "drhook-gc-monitor" };
        _reader.Start();
    }

    /// <summary>What the monitor asks the runtime for, for a reply to name.</summary>
    public static string Events => $"{RuntimeProvider}, keyword GC, informational";

    /// <summary>Open a session on the process, or say why it could not be. A target whose diagnostics are off
    /// (<c>DOTNET_EnableDiagnostics_IPC=0</c>) refuses at once; one that does not answer is given <paramref name="bound"/>.</summary>
    public static GcMonitor? TryOpen(int processId, TimeSpan bound, out string? whyNot) => TryOpen(processId, bound, BufferMB, out whyNot);

    internal static GcMonitor? TryOpen(int processId, TimeSpan bound, int bufferMB, out string? whyNot)
    {
        whyNot = null;
        using var limit = new CancellationTokenSource(bound);
        try
        {
            var client = new DiagnosticsClient(processId);
            EventPipeSession session = RequestTurn.Ask(processId, () => client.StartEventPipeSessionAsync(
                [new EventPipeProvider(RuntimeProvider, EventLevel.Informational, GcKeyword)],
                requestRundown: false, circularBufferMB: bufferMB, limit.Token), limit.Token).GetAwaiter().GetResult();
            // .NET 11 answers before the session is in force, and a collection in between comes without its start, with nothing told lost.
            // One thread of the runtime serves every request, so once it answers another the session is in force (finding 158).
            // Of the requests the library offers, this one changes nothing in the target; what it answers is not used.
            try { RequestTurn.Ask(processId, () => Task.Run(client.GetProcessEnvironment), limit.Token).WaitAsync(limit.Token).GetAwaiter().GetResult(); }
            catch (Exception) { session.Dispose(); throw; }
            return new GcMonitor(processId, session);
        }
        catch (OperationCanceledException) { whyNot = $"its runtime did not answer within {bound.TotalSeconds:0.#} s"; }
        catch (ServerNotAvailableException ex) { whyNot = $"its runtime has no diagnostics server to ask (DOTNET_EnableDiagnostics_IPC=0 turns it off): {ex.Message}"; }
        catch (Exception ex) { whyNot = $"{ex.GetType().Name}: {ex.Message}"; }
        return null;
    }

    /// <summary>Why the events ended before the session was closed, null while they come or when the target's end ended
    /// them.</summary>
    public string? Ended { get { lock (_lock) return _ended; } }

    /// <summary>What the collections did since the last call, and since the session opened at the first.
    /// <paramref name="stoppedAt"/>, a <see cref="Stopwatch"/> timestamp, is when the target stopped: the call waits until
    /// the events from before it have been read (<see cref="BatchArrival"/>). Null for a target that runs: what has been
    /// read so far, up to about 100 ms ago.</summary>
    public GcSummary Summarize(long? stoppedAt) => Summarize(stoppedAt, BatchArrival);

    internal GcSummary Summarize(long? stoppedAt, TimeSpan arrival)
    {
        if (stoppedAt is { } at)
        {
            TimeSpan left = arrival - Stopwatch.GetElapsedTime(at);
            if (left > TimeSpan.Zero) _reader.Join(left); // returns at once when the events have ended
        }
        lock (_lock)
        {
            Count(long.MaxValue);
            var summary = new GcSummary(_gen0, _gen1, _gen2, _pauseMs, _longestPauseMs, _heapBytes, _background is not null, _delayed, _restarts, _lost, EndMissing: false, _late);
            _toldUpTo = stoppedAt ?? _toldUpTo;
            _gen0 = _gen1 = _gen2 = _delayed = _late = 0;
            _restarts = _lost = 0;
            _pauseMs = _longestPauseMs = 0;
            return summary;
        }
    }

    /// <summary>The last summary, after the target's end: waits, at most <paramref name="bound"/>, until every event the
    /// runtime sent has been read. <see cref="GcSummary.EndMissing"/> when they did not all come.</summary>
    public GcSummary SummarizeAtTheEnd(TimeSpan bound)
    {
        _reader.Join(bound);
        bool whole;
        lock (_lock) whole = _whole;
        return Summarize(null) with { EndMissing = !whole };
    }

    /// <summary>How long a collection has been waiting on the debugger, when one is now: its suspension has begun, has not
    /// ended, and has been begun again. Null otherwise.</summary>
    public TimeSpan? WaitingOnDebugger
    {
        get
        {
            lock (_lock)
            {
                Count(long.MaxValue);
                return _suspendingSince != 0 && !_suspended && _restartsNow > 0 ? Stopwatch.GetElapsedTime(_suspendingSince) : null;
            }
        }
    }

    private void Read()
    {
        var reader = new NettraceReader(_session.EventStream);
        var block = new List<NettraceEvent>();
        long lostBefore = 0;
        try
        {
            while (reader.ReadBlock(block))
            {
                // The events' times are compared with a stop's, so both must come from one clock: Stopwatch's, on every platform.
                if (reader.Frequency != Stopwatch.Frequency) throw new InvalidDataException($"the trace's clock runs at {reader.Frequency} Hz, and Stopwatch's at {Stopwatch.Frequency}");
                long lost = reader.EventsLost - lostBefore;
                if (block.Count == 0 && lost == 0) continue;
                lostBefore = reader.EventsLost;
                lock (_lock)
                {
                    _lost += lost;
                    long newest = 0;
                    foreach (NettraceEvent e in block)
                    {
                        newest = Math.Max(newest, e.Timestamp);
                        if (e.Provider == RuntimeProvider && e.EventId is GCStart or GCEnd or GCRestartEnd or GCHeapStats or GCRestartBegin or GCSuspendEnd or GCSuspendBegin) _pending.Add((e, _order++));
                    }
                    // Count what is settled, so that a target that runs for hours with no reply keeps no list of its events.
                    Count(newest - SettledTicks);
                }
                block.Clear();
            }
            lock (_lock) _whole = true;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or ObjectDisposedException) { /* the target ended, or Dispose closed the session */ }
        catch (Exception ex) { lock (_lock) _ended = $"{ex.GetType().Name}: {ex.Message}"; }
    }

    // Under _lock: count the pending events up to a time, in the order they happened. A block is sorted for each thread and
    // not across them, and a collection's events can come from more than one thread.
    private void Count(long upTo)
    {
        if (_pending.Count == 0) return;
        _pending.Sort((a, b) => a.Event.Timestamp != b.Event.Timestamp ? a.Event.Timestamp.CompareTo(b.Event.Timestamp) : a.Order.CompareTo(b.Order));
        int counted = 0;
        for (; counted < _pending.Count && _pending[counted].Event.Timestamp <= upTo; counted++)
        {
            NettraceEvent e = _pending[counted].Event;
            ReadOnlySpan<byte> payload = e.Payload.Span;
            switch (e.EventId)
            {
                case GCStart:
                    uint generation = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
                    _gen0++;
                    if (e.Timestamp <= _toldUpTo) _late++;
                    if (generation >= 1) _gen1++;
                    if (generation >= 2) _gen2++;
                    if (BinaryPrimitives.ReadUInt32LittleEndian(payload[12..]) == BackgroundCollection) _background = BinaryPrimitives.ReadUInt32LittleEndian(payload);
                    break;
                case GCEnd when _background == BinaryPrimitives.ReadUInt32LittleEndian(payload):
                    _background = null; // others start and end while it runs
                    break;
                case GCSuspendBegin when BinaryPrimitives.ReadUInt32LittleEndian(payload) is SuspendForGC or SuspendForGCPrep:
                    (_suspendingSince, _suspended, _restartsNow) = (e.Timestamp, false, 0);
                    break;
                case GCRestartBegin when _suspendingSince != 0 && !_suspended:
                    _restartsNow++; // the runtime gave up this suspension and begins it again
                    break;
                case GCSuspendEnd when _suspendingSince != 0:
                    _suspended = true;
                    if (_restartsNow > 0) { _delayed++; _restarts += _restartsNow; }
                    break;
                case GCRestartEnd when _suspendingSince != 0 && _suspended:
                    double pause = Stopwatch.GetElapsedTime(_suspendingSince, e.Timestamp).TotalMilliseconds;
                    _pauseMs += pause;
                    _longestPauseMs = Math.Max(_longestPauseMs, pause);
                    _suspendingSince = 0;
                    break;
                case GCHeapStats when payload.Length >= 64:
                    // Each generation's size and what was promoted from it, for 0, 1, 2 and the large objects; the pinned
                    // objects' come after the fields that were there before them (GCHeapStats_V2).
                    long bytes = 0;
                    for (int g = 0; g < 4; g++) bytes += BinaryPrimitives.ReadInt64LittleEndian(payload[(g * 16)..]);
                    if (payload.Length >= 102) bytes += BinaryPrimitives.ReadInt64LittleEndian(payload[94..]);
                    _heapBytes = bytes;
                    break;
            }
        }
        _pending.RemoveRange(0, counted);
    }

    /// <summary>Close the session. The runtime is asked to end it, within a bound; a target that has ended needs no asking.</summary>
    public void Dispose()
    {
        using (var limit = new CancellationTokenSource(StopBound))
        {
            try { RequestTurn.Ask(_processId, () => _session.StopAsync(limit.Token), limit.Token).GetAwaiter().GetResult(); }
            catch (Exception) { /* the target has ended, or does not answer: closing the stream below ends the session there */ }
        }
        _reader.Join(StopBound);
        _session.Dispose();
    }
}
