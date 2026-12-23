# Finding 129 — a debugged target's GC stalls beside a thread that has just started

**Status:** OPEN — measured on omega (macOS 27.0.1 arm64, .NET 10.0.9, 18 cores) and on the six test runners (.NET
10.0.16, 3 or 4 cores), 2026-12-15. On 2026-12-21 Rider, the oracle, stalled as DrHook does once its Monitoring was off.
An EventPipe session of GC events shortens the stall, on omega from tens of seconds to about 2 s at most (findings 130
and 131). What DrHook does about it is Martin's decision. Filed upstream on 2026-12-21, on Martin's word, as
[dotnet/runtime#139676](https://github.com/dotnet/runtime/issues/139676): related to #66759 (2022, the same thread-start
patch, count and loop, under VS Code) and #58471.

**On .NET 11.0.1 it did not come** (omega, 2026-12-23): 0 of 35 runs under DrHook in probe 129's seven cases with a debugger stalled, the
longest beat 60 ms. The same hour on 10.0.16, the case with a tight spinner and new threads and no stops stalled in 5 of 5 runs, the
longest beat 26.4 s. The branch that backs off is still in the runtime's source (`ThreadSuspend::SuspendEE`, release/11.0), so what
changed is not known. Records: [`129-gc-stall/`](129-gc-stall/), `omega-2026-12-23-net10.txt` and `-net11.txt`.

## The question

Probe 128's target sometimes made no progress after a breakpoint stop and a continue, for 5 s to more than 60 s, and
never without a debugger (finding 128). Its GC was in `ThreadSuspend::SuspendEE`'s branch that backs off while the
runtime's debugger counts a thread stopped at an unsafe place. That target had a thread spinning in a loop with no call,
stopped at a breakpoint each beat, and started a thread each beat. Which of these does the stall need?

## The probe

`129-gc-stall-smoke.cs [runs] [beats] [case]`, with `129-gc-stall-target.cs`. Each beat the target keeps 4 MB more,
starts a thread that sleeps (or not), collects generation 0, and writes how long the beat took to a report, flushed at
once; the beat is its own measure of a stall. Cases cross a thread spinning with no call, with a call, or none; a new
thread each beat or none; and a breakpoint stop each beat, a session that never stops, or no debugger. A run is bounded:
30 s for a stop, 60 s for a run with none, then the target is killed.

Its hypothesis, written before the run: the stall needs the spinning thread with no call, and an event the runtime's
debugger sends while the GC suspends the runtime.

## Observed, 5 runs of 30 beats a case

| Spinning thread | New thread each beat | Debugger | Runs that stalled | Longest beat |
|---|---|---|---|---|
| no call | yes | DrHook, a stop each beat | 5 of 5 | 29 254 ms |
| no call | yes | DrHook, no stop | 5 of 5 | 41 623 ms |
| no call | no | DrHook, a stop each beat | 0 of 5 | 1.6 ms |
| no call | no | DrHook, no stop | 0 of 5 | 1.7 ms |
| none | yes | DrHook, a stop each beat | 5 of 5 | 27 613 ms |
| with a call | yes | DrHook, a stop each beat | 5 of 5 | 24 127 ms |
| no call | yes | none | 0 of 5 | 1.6 ms |
| none | yes | DrHook, no stop (1 run, sampled) | 1 of 1 | 27 113 ms |

A run stalled when a beat took over 1 s or beats were missing. The hypothesis is falsified: the spinning thread plays
no part, nor do the breakpoint stops. A beat that starts a thread and collects, in a target DrHook debugs, stalls;
with no new thread, or with no debugger, no beat took over 2 ms.

The stall happened within a session that never stopped the target: between its launch and the target's end DrHook
continued the callbacks the runtime sent, and marked each module with a PDB as user code at its load, nothing more.

## On the test runners (run 49570981228, 3 runs of 30 beats a case)

| Runner | Runs that stalled | Longest beat with a new thread each beat | Longest without |
|---|---|---|---|
| macOS x64 (macOS 26.7.3, 4 cores) | 3 of 18 | 1 983 ms | 48 ms |
| macOS arm64 (macOS 26.7.3, 3 cores) | 0 of 18 | 485 ms | 65 ms |
| Linux x64 (Ubuntu 24.04, 4 cores) | 0 of 18 | 66 ms | 4 ms |
| Linux arm64 (Ubuntu 24.04, 4 cores) | 0 of 18 | 207 ms | 2 ms |
| Windows x64 (4 cores) | 0 of 18 | 64 ms | 26 ms |
| Windows arm64 (4 cores) | 0 of 18 | 95 ms | 27 ms |

On every platform a beat that starts a thread takes longer under a debugger than without one, tens to hundreds of
milliseconds against a few. Only on macOS does it reach seconds: up to 2 s on the macOS x64 runner, and 4 s to 41 s on
omega in every run. Omega differs from the runners in its runtime (10.0.9 against 10.0.16), its cores (18 against 3 or
4) and its macOS (27.0.1 against 26.7.3); which of these makes the difference is not known. Between 10.0.9 and 10.0.16
the runtime changed in this area, among others: "Initialize debugger sequence map before binding patches" (#133073, a
deadlock of a thread that binds debugger patches and waits for a debugger suspension), "Handle QueueUserAPC2 failure
during thread suspension" (#130147) and "Fix GC hole when method return is hijacked for GC suspension" (#131708).
None is plainly this case: the stalled new thread waits in `DispatchPatchOrSingleStep`, not where #133073's did.

## On omega under .NET 10.0.16

Martin installed SDK 10.0.405 with runtime 10.0.16 on omega, beside 10.0.9. The eight cases again, 5 runs each: every
case with a new thread each beat stalled, 25 runs of 25, the longest beat 46 617 ms; with no new thread, or no
debugger, none did, the longest beat 32 ms. So the runtime's version is not what makes omega's stalls last tens of
seconds. Nor is the number of processors the runtime sees: with `DOTNET_PROCESSOR_COUNT=4` the case with no spinning
thread, a new thread each beat and no stop stalled in 5 runs of 5, up to 33 s, and in one of them no beat ended in
60 s. What `DOTNET_PROCESSOR_COUNT` does not change remains: the operating system scheduling the target's threads on
18 cores against 3 or 4, and macOS 27 against 26.

## The stacks of a stalled target

`sample` of the target 3 s into a stall in the last case (record `omega-minimal-case-target-sample.txt`):

- The main thread: `GC.Collect` → `GCHeap::GarbageCollectGeneration` → `ThreadSuspend::SuspendEE`, alternating
  `SuspendAllThreads` with `RestartEE`, as in finding 128.
- The thread just started (and one started after it, during the sample): at its first managed code, a hardware
  exception the runtime's debugger takes, `Debugger::FirstChanceNativeException` →
  `DebuggerController::DispatchNativeException` → `DispatchPatchOrSingleStep` → `Thread::RareDisablePreemptiveGC` →
  `WaitSuspendEventsHelper`: waiting for a suspension of the runtime to end.

## The runtime's source (release/10.0), read against the stacks

- `Debugger::ThreadCreated` (debugger.cpp), called for every new runtime thread while a debugger is attached, creates a
  `DebuggerThreadStarter`, which sets a patch at the thread's first managed instruction; hitting it sends the debugger
  its `CreateThread`. So with any debugger attached, every new thread hits a debugger patch at its start.
- `DebuggerController::DispatchPatchOrSingleStep` (controller.cpp) raises the count of threads at unsafe places
  (`IncThreadsAtUnsafePlaces`) for a thread that is not at a safe place, before `SENDIPCEVENT_BEGIN`, and lowers it
  after `SENDIPCEVENT_END`. `SENDIPCEVENT_BEGIN` (debugger.h) takes the thread store lock for a debugger suspension.
- `ThreadSuspend::SuspendEE` (threadsuspend.cpp), with a debugger attached and that count above 0, restarts the runtime,
  yields, and starts again.

Read together, and not proven: the new thread has raised the count and waits for the GC's suspension to end; the GC
finds the count raised, restarts the runtime and suspends it again at once; the new thread gets through only when it
runs between a restart and the next suspension. That fits stalls that end by chance after seconds, and one that ended
as soon as `sample` suspended and resumed the target's threads. Every piece of it is the runtime's own debugger inside
the target, which every .NET debugger uses; nothing in it is a call DrHook makes.

## Rider, the oracle (2026-12-21)

Probe 129's target, made into a project (record `rider-project/`): its beat loop byte-identical, run "none yes 30",
Debug build, runtime 10.0.16, on omega. Martin ran it under Rider with no breakpoint; DrHook ran it through drhook-mcp:
a launch, `drhook_break_clear`, `drhook_continue`.

| Debugger | Runs that stalled | Longest beats |
|---|---|---|
| None | 0 of 1 | 2.1 ms |
| Rider, Monitoring "On Debug or Run" (its setting until then) | 0 of 5 | 164, 248, 379, 158, 318 ms |
| DrHook | 6 of 6 | 14.0, 12.9, 12.4, 9.1, 6.2, 33.9 s |
| Rider, Monitoring "Never" | 3 of 3 | 1.5, 28.7, 36.8 s |

At first Rider did not stall and DrHook did, so it looked as if DrHook did something Rider does not. The target wrote out
what it could see of its debugger. Rider's runs had:
- `DOTNET_DiagnosticPorts=…,connect,suspend`: Rider starts the target held at a diagnostic port;
- `DOTNET_MODIFIABLE_ASSEMBLIES=debug`;
- the apphost rather than `dotnet exec`;
- about 240 methods compiled by the JIT, against DrHook's 55 to 90.

Each was put to DrHook in turn, along with what else DrHook could be doing. One at a time, every one of these still
stalled under DrHook (records `omega-2026-12-21-rider-and-drhook.txt` and `omega-2026-12-21-probe129-variants.txt`):

- **Just My Code marking:** the engine with `MarkUserCode` removed, 3 of 3 (up to 12.7 s).
- **How fast DrHook continues:** the engine timestamped. DrHook continues every callback within 0.1 ms. Each long gap
  comes before the new thread's `CreateThread` reaches DrHook, so the wait is inside the target, before the event is
  sent.
- **The priority the target inherits:** the probe under `taskpolicy -a`, the resource policies macOS gives
  applications, 3 of 3 (up to 19.1 s).
- **The apphost** instead of `dotnet exec`: 21.1 s.
- **`DOTNET_MODIFIABLE_ASSEMBLIES=debug`:** 11.3 s.
- **An attach** instead of a launch: the target waited for a debugger, and DrHook attached. The third beat took 25.9 s.
  The attach failed for want of a synchronized stop within 10 s, and once DrHook had detached every beat took about
  1 ms.

The JIT's compile time, 6.7 to 29.9 s in stalled runs, followed the stall. Under `DOTNET_MODIFIABLE_ASSEMBLIES=debug` it
was 17 ms while the target still stalled, so it was a bystander.

What remained was the diagnostic port. Rider's Monitoring pane, set to "Never", took it away, and Rider stalled. A
session of GC events under DrHook (`dotnet-trace`, `Microsoft-Windows-DotNETRuntime:0x1:4`, opened before the beats)
took the stall away: 0 of 3, longest beats 414, 290 and 501 ms; the same setup with no session, 2 of 2. Probe 130 then
separated the session's events from its being open (finding 130).

## The back-off in the traces

Read by event id (`gc-trace-reader.cs`, record `omega-2026-12-21-gc-traces.txt`), the three `dotnet-trace` sessions
show the loop the source reading describes. In each run every collection backed off, 30 of 30. Within each run's
suspensions the runtime restarted 13,329, 4,053 and 14,212 times, up to 6,034 times in one. Each run's longest
suspension is its longest beat: 413.6/414.3, 289.8/290.4, 500.2/500.7 ms. So a beat's length is the GC's
suspension, spent restarting while the debugger's count of threads at unsafe places is raised. The traces themselves
(about 0.5 MB each) are kept on omega in `~/diag/probe129-rider/traces/` until this finding closes.

## Not known

- Which of omega's differences from the runners makes its stalls last seconds to tens of seconds: the 18 cores the
  operating system schedules on, or macOS 27. Not the runtime's version, nor the processor count the runtime sees.
- Why a session of GC events ends the back-off sooner (finding 130), and what Rider's Monitoring asks for through
  its diagnostic port.
- Where in `DispatchPatchOrSingleStep` the new thread waits (offset +764 has no line here).
- How often ordinary code meets it: a thread starting while a GC suspends the runtime, under a debugger. Probe 128's
  target, not built for it, met it.

One anomaly in the seven-case run: `LateCallback` (`ObjectDisposedException after queue disposed`) at the dispose of a
session whose stalled target the probe had killed.

## Records

`129-gc-stall/`:

- `omega-seven-cases.txt`: the first seven cases, 5 runs each.
- `omega-minimal-case.txt`: the case with no spinning thread, a new thread each beat and no stop, 1 run.
- `omega-minimal-case-target-sample.txt`: `sample` of that run's target, 3 s into its stall, 1 s.
- `runner-49570981228-<platform>.txt`: the eight cases, 3 runs each, on each test runner.
- `omega-10.0.16-eight-cases.txt`: the eight cases on omega under .NET 10.0.16, 5 runs each.
- `omega-10.0.16-processor-count-4.txt`: the case with no spinning thread, a new thread each beat and no stop, with
  `DOTNET_PROCESSOR_COUNT=4`, 5 runs; its target reports the runtime it ran on.
- `rider-project/`: probe 129's target as the project Rider ran, with its `global.json`.
- `omega-2026-12-21-rider-and-drhook.txt`: every run of that project on 2026-12-21, under no debugger, Rider (Monitoring
  on and off) and DrHook (as is, and each variant), each report with its context.
- `omega-2026-12-21-probe129-variants.txt`: probe 129's minimal case as committed, with the engine's Just My Code
  marking removed, under `taskpolicy -a`, and with the engine timestamped (each callback's arrival, take and continue).
- `gc-trace-reader.cs` and `omega-2026-12-21-gc-traces.txt`: the reader of the three `dotnet-trace` sessions, and what
  it read.
