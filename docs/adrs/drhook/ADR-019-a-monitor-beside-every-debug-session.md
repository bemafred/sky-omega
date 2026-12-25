# ADR-019: A Monitor Beside Every Debug Session — a Standing EventPipe Session of GC Events, Summarized in Every Reply

**Status:** Accepted — 2026-12-21. Proposed the same day in Martin's direction. Probes 131 to 133 answered how the session
is opened and when its events are there; Martin accepted it with the reply's fields of decision 3 ("Do it.").

## The question

Martin, 2026-12-21, after findings 129 and 130: "I see no issue with DrHook being both a capable debugger and a
monitor, for an agent that ought to be easier to use, I suspect. More thorough runtime inspectability. Faster results
due to more insights."

Two reasons meet here:
- **A stall that every debugger brings on.** A debugged target that starts a thread while it collects can stall for
  seconds to tens of seconds. An EventPipe session of GC events beside the debugger shortens it to about 2 s at
  most.
- **What an agent cannot see between two stops.** Collections, their pauses, the heap's size. Today an agent has to
  think to ask for them, and at a stop only a func-eval reads them (finding 128).

## Context

### What is established (findings 128 to 132, omega, runtime 10.0.16)

- **The stall is the runtime's, under any debugger.**
  - Every new thread's first managed code is a patch of the runtime's own debugger. Until the thread's event is sent,
    the runtime counts the thread as stopped at an unsafe place.
  - A collection that suspends the runtime meanwhile restarts it and tries again (`ThreadSuspend::SuspendEE`).
  - On omega that took 4 to 47 s under DrHook in every run. Under Rider it was as long once Rider's Monitoring was off:
    3 of 3, up to 36.8 s. With Monitoring on, Rider's runs did not stall: 0 of 5, longest beats 158 to 379 ms.
  - On the six test runners (3 or 4 cores) it stalls at most 2 s
    ([finding 129](../../../poc/drhook-engine/findings/129-gc-stall.md)).
- **GC events shorten it; an open session does not.** Under DrHook
  ([finding 130](../../../poc/drhook-engine/findings/130-eventpipe-session.md)):
  - A session of `Microsoft-Windows-DotNETRuntime`, keyword GC (`0x1`), informational: 0 of 3 stalled, longest beats
    146 to 976 ms.
  - A session that was open and wrote no GC events stalled as no session did: 3 of 3, up to 23.1 s.
  - In 50 more launches with such a session 5 had a beat over 1 s, the longest 2.1 s
    ([finding 131](../../../poc/drhook-engine/findings/131-monitor-at-launch.md)).
  - Every collection still backed off, up to 9,068 restarts in one suspension. The events shorten the wait; they do
    not remove it.
  - Why they shorten it is not established.
- **Its cost without a debugger** is about a millisecond a collection: beats of 3.4 ms against 2.2 ms.
- **The same events show the debugger's own effect.** A restart between a suspension's begin and end is the GC waiting
  on the debugger. In the traces each run's longest suspension was its longest beat.

### What DrHook does today (verified 2026-12-21)

- **No session runs during a debug session.** `drhook_snapshot` opens one, in drhook-mcp, for its capture only:
  - the sample profiler, and the runtime's exception, GC and contention events, at informational;
  - a rundown, and a trace bounded at 64 MiB (`StackInspector`).
- **The replies' `metrics`** are what .NET's `Process` reads of the target, in the worker (`MeasureTarget`):
  - working set, private bytes (none on macOS) and thread count, with their changes;
  - no GC numbers (finding 128).
- **A session cannot be opened while the debugger holds the target.** With the target at a breakpoint stop,
  `dotnet-trace collect` waited for 5 s and more. It completed within 2 s of the continue, and the beats then did not
  stall (longest 673 ms).
- **The public diagnostics client** (`Microsoft.Diagnostics.NETCore.Client` 0.2) opens sessions by process id and can
  `ResumeRuntime`. Its reversed server, which Rider's way of starting a target needs, is not public.

### What Rider does (observed 2026-12-21)

- **Monitoring "On Debug or Run" was the setting.** Its target was started with
  `DOTNET_DiagnosticPorts=<a socket of Rider's>,connect,suspend`: the runtime connects to Rider at its start and waits
  until Rider resumes it.
- **With Monitoring "Never"** the variable was gone, and Rider's target stalled.
- **What Rider asks for through the port is not observed.** That it includes GC events is a reading.

## Decisions

1. **Every debug session has a monitor.** A launch and an attach alike get an EventPipe session of GC events
   (`Microsoft-Windows-DotNETRuntime`, keyword `0x1`, informational):
   - opened by the session's worker, beside its `DebugSession`;
   - read on a thread of its own;
   - ended with the debug session.

   It is the debugger's, not an option: no flag turns it off (no behaviour flags).
2. **It is open before the target can start threads.**
   - For an attach, before the debugger attaches. With no session 2 of 5 attaches to a target starting threads failed on
     omega for want of a synchronized stop; with the session first none of 5 did
     ([finding 132](../../../poc/drhook-engine/findings/132-monitor-at-attach.md)).
   - For a launch, while dbgshim's runtime-startup callback holds the target's runtime: its diagnostics server is up, and
     neither a debugger nor managed code runs yet. In 20 of 20 launches on macOS, Linux and Windows the session was open
     before the entry-module hold and saw the target's first collection (finding 131). The engine already holds that
     callback on Windows, for its attach (finding 111); on macOS and Linux it would hold it too.
3. **Every reply summarizes, over the time since the previous reply,** in `metrics.gc`, wherever `metrics` is today and in the
   reply that tells of the target's end:

   ```json
   "gc": { "gen0": 30, "gen1": 6, "gen2": 3, "pauseMs": 772.6, "longestPauseMs": 359.2, "heapMB": 116.4,
           "waitedOnDebugger": { "collections": 30, "restarts": 9320 } }
   ```

   - The generations count as `GC.CollectionCount` does: `gen0` is every collection. None is reported as zeros.
   - `backgroundRunning`, only while true: a collection of generation 2 that runs in the background is counted from its
     start, and at a stop its thread is held too, so it has no heap size yet. Added after the first use of the built monitor,
     where a step's reply counted such a collection and had no `heapMB`.
   - `waitedOnDebugger` is the debugger's own effect: the suspensions that the runtime began again, and how often. It is
     there only when there were some.
   - `incomplete` says that events are missing: the target lost some, written faster than they could be sent, or its last ones
     never came, as when it is killed. The numbers are then from the events that came: at least so many collections
     (finding 156).
   - `notMeasured`, with the reason, stands in place of the numbers when the monitor does not run, so that none and not
     measured cannot be taken for each other.
   - Counts and lengths, never the events. They fill finding 128's gap without a func-eval.
   - **A reply at a stop waits for the events from before it.** The runtime sends them in batches, also while the target
     is held; the reply waits until 300 ms after the stop (probe 133). A step's reply takes that much longer. Without the
     wait a collection just before a stop would be told of one reply late.
   - **The engine reads the trace itself** (`NettraceReader`). TraceEvent, which `drhook_snapshot` uses, keeps the newest
     events until later ones arrive, and at a stop none do: the last collection would always be missing.
4. **Every launch and attach reply says whether the monitor runs,** in `monitor`. It names its events when it does. When it
   could not be opened, the reply gives the reason: the target has no diagnostics server
   (`DOTNET_EnableDiagnostics_IPC=0`), or an open that did not complete in its time. A wait that times out while a
   collection waits on the debugger says that too. An open that fails is an anomaly, and the debug session goes on without the
   monitor. Nothing is silent.
5. **Its resources are bounded at introduction:** a buffer of at most 64 MB in the target, taken as events come (4 MB until 2026-12-25,
   finding 156); events counted and dropped within about a
   second; 5 s for the open, 2 s for the close, and 1 s for the last events at the target's end.

## Consequences

- The stall's tens of seconds become, on omega, about 2 s at most in the runs so far (findings 130 to 132), mostly
  hundreds of milliseconds. A collection while a thread starts still waits on the debugger, and the replies would say
  how long.
- A launch takes the time of the open: 11 to 29 ms on omega, less on the 4-core machines.
- The monitor changes the target's timing, about a millisecond a collection without a debugger. The replies say it
  runs, so a measurement through DrHook is read with it in mind.
- It rests on an effect whose reason is not known. A runtime version could change it. Probe 130 is its guard, run on
  omega and the runners at each runtime update.
- A target with its diagnostics disabled gets no monitor and stalls as before; the replies say so.
- drhook-mcp's `drhook_snapshot` opens a session of its own; the runtime allows several at once.

## Questions

1. **A launch: how the session is open before `main`.** Answered by probe 131: in dbgshim's startup callback (decision
   2). The ways not taken:
   - (a) `DOTNET_DefaultDiagnosticPortSuspend=1` works, but the target's own .NET children inherit it and never start,
     unless DrHook clears it in the target first; and `Launch` has no pid yet when the runtime waits.
   - (b) A session from the environment works, but every .NET process the target starts writes a trace of its own.
   - (c) Asked at the hold, it missed the first collections in 8 of 10 launches on omega.
   - (d) Asked as the launch returns, it is a race the hold won in 10 of 10 on omega.
2. **An attach: the session first.** Answered by probe 132: yes (decision 2).
3. **What the replies carry, and under which names.** Answered: decision 3. Where the session saw every collection, its
   counts by generation and heap size equal the target's own, and its pause is within 5 ms over 30 collections (finding
   131).
4. **Which events beyond GC.** Only with a named consumer. Candidates: thread start and end (ADR-018's thread view),
   lock contention, the thread pool. None is named yet.
5. **Why the GC events shorten the back-off** (finding 130). Not known. The monitor stands on its numbers; the shorter
   stall is relied on with probes 130 and 131 as the guard.
6. **Windows and Linux.** The session goes over a named pipe or a socket, as `drhook_snapshot`'s does. Probe 130
   opened it under a debugger on all six runners (run 50810823834). No case stalled there. Every runner's collections
   backed off under a debugger: 451 to 18,303 restarts in 3 runs. The GC events shortened the longest wait on Linux
   (97.5 to 10.9 ms on arm64), on Windows arm64 (63.3 to 2.4 ms) and on macOS arm64 (819.9 to 209.1 ms); not on macOS
   x64 (318.5 to 340.4 ms). Probes 131 and 132 opened it at a launch and
   before an attach on omega-ubuntu and omega-windows, both arm64. x64 remains, for the runners once it is built.

## The analysis

- A probe of each way in question 1, under DrHook's launch: done, probe 131 (finding 131).
- A probe of question 2: done, probe 132 (finding 132).
- The summary of question 3 compared with the target's own numbers: done for a whole run (finding 131). Over the window
  between two replies: done, probe 133 (finding 133) and `GcMonitorTest`.
- Probe 130 on the six runners: done (question 6). Under a debugger the back-off is on every platform. The GC events
  shortened it clearly on four runners. Windows x64 waited little either way, and on macOS x64 they did not shorten it.

## Related

- [ADR-016](ADR-016-debugger-resilience-and-recovery.md): the worker per session. The monitor lives and ends with it,
  and a lost monitor is an anomaly, not a lost session.
- [ADR-018](ADR-018-debugging-a-multi-threaded-target.md): a thread view could use thread events from the same session.
- [ADR-012](ADR-012-debug-state-surfaces.md): the views could show the GC summary.
- Finding 128: the GC numbers not built at a stop. Sky and Martin's research note of 2026-12-15 asked that a debugger
  tell its own effects from the target's behaviour; the back-off count in decision 3 does that.
- Upstream: filed 2026-12-21 as [dotnet/runtime#139676](https://github.com/dotnet/runtime/issues/139676), apart from
  this ADR. A fix in the runtime would make the monitor's part in shortening the stall unnecessary, though not its
  other reasons.
