# Finding 129 — a debugged target's GC stalls beside a thread that has just started

**Status:** OPEN — measured on omega (macOS 27.0.1 arm64, .NET 10.0.9, 18 cores) and on the six test runners (.NET
10.0.16, 3 or 4 cores), 2026-12-15. Another debugger (Rider) not tried yet.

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

## Not known

- Which of omega's differences from the runners makes its stalls last seconds to tens of seconds: the 18 cores the
  operating system schedules on, or macOS 27. Not the runtime's version, nor the processor count the runtime sees.
- Whether Rider, debugging the same target, sees the same stalls: the oracle for whether any debugger does.
- Where in `DispatchPatchOrSingleStep` the new thread waits (offset +764 has no line here).
- How often ordinary code meets it: a thread starting while a GC suspends the runtime, under a debugger.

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
