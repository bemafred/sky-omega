namespace SkyOmega.DrHook.Engine.Monitoring;

/// <summary>What a target's collections did in a window of time (<see cref="GcMonitor"/>, ADR-019).</summary>
/// <param name="Gen0">Collections of generation 0 or above, as <see cref="GC.CollectionCount"/> counts: all of them.</param>
/// <param name="Gen1">Collections of generation 1 or above.</param>
/// <param name="Gen2">Collections of generation 2.</param>
/// <param name="PauseMs">How long collections held the target's threads, from the start of each suspension until the
/// threads ran again, the time spent waiting on the debugger included.</param>
/// <param name="LongestPauseMs">The longest of those pauses.</param>
/// <param name="HeapBytes">The heap's size after the last collection that has ended, in this window or before it; null before
/// the first.</param>
/// <param name="BackgroundRunning">True when a collection of generation 2 runs in the background now, beside the target's
/// threads. It is counted from its start, and the heap's size after it comes at its end.</param>
/// <param name="DelayedByDebugger">Suspensions that the runtime gave up and began again because the debugger had a thread at
/// an unsafe place, most often one just started (finding 129). This is the debugger's effect, not the target's.</param>
/// <param name="Restarts">How many times it began again, over all of them.</param>
/// <param name="EventsLost">Events the target wrote faster than its buffer was emptied, and which never came. When there are any,
/// the other numbers are what the events that came show, and the collections were at least so many.</param>
/// <param name="EndMissing">True in the summary at the target's end when the trace has no end: the target was killed, or its last
/// events did not come in the time given. Then too the collections were at least so many.</param>
/// <param name="Late">How many of these collections began before the last stop that a summary was given for, and are not in that one: their events
/// came later than it waited (<see cref="GcMonitor.BatchArrival"/>).</param>
public sealed record GcSummary(int Gen0, int Gen1, int Gen2, double PauseMs, double LongestPauseMs, long? HeapBytes, bool BackgroundRunning, int DelayedByDebugger, long Restarts, long EventsLost, bool EndMissing, int Late);
