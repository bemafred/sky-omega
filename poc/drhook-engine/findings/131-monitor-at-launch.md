# Finding 131 — a launched target's session of GC events can be open before its first statement: in dbgshim's startup callback

**Status:** OBSERVED — on omega (macOS 27.0.1 arm64, .NET 10.0.16, 18 cores), omega-ubuntu (Ubuntu 26.04.1 arm64,
.NET 10.0.14, 4 cores) and omega-windows (Windows 11 arm64, .NET 10.0.16, 4 cores), 2026-12-21. x64 is not tried. The
way that worked needed a change in the engine, tried in a scratch clone first and built the same day with ADR-019
(`DebugSession.Launch`'s `whileRuntimeHeld`).

## The question

ADR-019 (Proposed) puts an EventPipe session of GC events beside every debug session. For a launch it must be open before
the target starts its first thread, and a session cannot be opened while the debugger holds the target at a stop. How is
it opened in time?

## The probe

`131-monitor-at-launch-smoke.cs [runs] [beats] [case]`, with `131-monitor-at-launch-target.cs`. The target's first
statement starts a thread and its second collects. After its beats it reports the runtime's own numbers of its
collections, and starts itself as a .NET child. The cases are ways to open the session:

- **after the launch:** requested as `DebugSession.Launch` returns; the entry-module hold waits up to 500 ms for it.
- **at the hold:** requested at the hold, and the target resumed at once.
- **port suspend:** `DOTNET_DefaultDiagnosticPortSuspend=1`. The runtime waits at its start until a client resumes it.
- **port suspend, cleared:** the same, and the client sets the variable to 0 in the target before it resumes it.
- **environment:** `DOTNET_EnableEventPipe` and its companions, into a file.
- **startup callback:** opened while dbgshim's runtime-startup callback holds the target's runtime. The engine has to
  call out at that moment, so for this finding the case ran in a scratch clone (record `engine-variant.diff`).

The runtime's startup (release/10.0 77a1a81, `ceemain.cpp` `EEStartupHelper`) gives the order: the diagnostics server
starts (line 723), waits there if its port is set to suspend (724), and only then does the runtime start its debugger
(853), which waits for dbgshim (`debugger.cpp` line 2000 on macOS and Linux). So in the callback the diagnostics server is
up, and neither a debugger nor managed code runs.

## Observed: 30 beats a run

| Way | omega, 10 runs: open before the hold / saw collection 1 / longest beat | omega-ubuntu, 5 runs | omega-windows, 5 runs | The target's own child |
|---|---|---|---|---|
| **startup callback** | **10 / 10 / 0.7 s** | 5 / 5 / 13 ms | 5 / 5 / 14 ms | ended |
| port suspend, cleared | 10 / 10 / 0.9 s | 5 / 5 / 12 ms | 5 / 5 / 12 ms | ended |
| port suspend | 3 / 3 / 0.6 s (3 runs of 5 beats) | 5 / 5 / 14 ms | 5 / 5 / 24 ms | **never ended**, 13 of 13 |
| environment | from the start / 10 / 2.1 s | – / 5 / 12 ms | – / 5 / 11 ms | ended, and left a trace of its own |
| after the launch | **0** / 10 / 2.0 s | 4 / 5 / 25 ms | 5 / 5 / 19 ms | ended |
| at the hold | 0 / **2** / 1.2 s | 0 / 5 / 9 ms | 0 / 5 / 20 ms | ended |
| no session | – / – / 18.4 s (3 runs, all with beats over 1 s) | – / – / 78 ms | – / – / 63 ms | ended |

- **The startup callback works every time,** 20 of 20 on three systems. On omega the open took 11 to 29 ms, on
  omega-ubuntu 5 to 9 ms, on omega-windows about 1 ms, all of it added to the launch. No variable is set, so nothing
  reaches the target's own children.
- **Asked as the launch returns, it is a race.** On omega the hold came 16 to 24 ms after `Launch` returned, and the
  request then waited until the target was resumed. The probe's hypothesis, that this way is always open before the hold,
  is falsified.
- **Asked at the hold, it comes too late** on omega: 8 of 10 sessions missed the target's first one or two collections.
- **The startup suspend reaches the target's children.** They inherit the variable, and wait at their start for a client
  that never comes. Clearing it in the target before the resume ends that. It also needs a second thread that finds the
  target before `Launch` has its pid: the wait comes before dbgshim's callback, so `Launch` is still waiting.
- **The environment** needs no client, but every .NET process the target starts writes a trace of its own.

## The session's numbers are the target's own

In every run where the session saw collection 1 and all after it, its collections by generation and its last heap size
equal the target's `GC.CollectionCount` and `GC.GetGCMemoryInfo`. Its pause, from each suspension's begin to the restart
after the collection, is within 5 ms of `GC.GetTotalPauseDuration` over 30 collections, back-offs included. Two omega runs
of "at the hold" differ by 192 and 7 ms: their session opened during the first suspension.

## GC events shorten the stall; they do not end it

On omega 50 launches had a session of GC events. In 5 of them a beat took over 1 s, the longest 2.1 s; in one of the 5 the
session opened only during that beat. With no session, 3 of 3 runs had beats of 11 to 18 s. Finding 130 had concluded from
3 runs that the events keep the stall away; it is corrected.

## Not known

- x64: neither rig has it. The six runners can say (workflow choice `131-133-monitor`).

## Records

`131-monitor-at-launch/`:

- `omega-first-5-beats.txt`: every way once, 5 beats.
- `omega-four-ways.txt`: after the launch, at the hold, port suspend cleared, environment; 10 runs each.
- `omega-startup-callback.txt`: the startup callback, 10 runs, from the scratch clone.
- `omega-control-and-port-suspend.txt`: no session, and port suspend with 5 beats; 3 runs each.
- `omega-ubuntu.txt`, `omega-windows.txt`: all seven, 5 runs each, at scratch commit 5fa757e (c9d8832 and the variant).
- `engine-variant.diff`: the engine's and the probe's change for the startup callback.
- `omega-startup-callback-in-the-engine.txt`, and the same for `omega-ubuntu` and `omega-windows`: the startup callback once
  the engine had it, 10, 5 and 5 runs. Open before the hold, and collection 1 seen, in all 20.
