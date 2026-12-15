# Finding 126 — a removed breakpoint still stopped the session: hits other threads made before the removal, and a pending breakpoint the removal did not see

**Date:** 2026-12-15
**Status:** **FIXED** in `9d9dc7e`.

## The question

CI 49404565285 (macOS x64): `WorkerTest.AWorkerThatStopsAnswering` expected the discard to journal "running" as its
target's last known state, and the journal had a Breakpoint stop at the line whose breakpoint `drhook_break_clear` had
removed. The log could not tell two explanations apart:
- the worker had not yet reported "running" when the test stopped it, so the state was the launch's own stop;
- the removed breakpoint stopped the target again.

`6f4ed6c` made the test wait for "running". The second explanation had two paths in the code, unobserved:
- `DebugSession.WaitForStop` surfaced a Breakpoint stop whose breakpoint has no entry as a Breakpoint stop;
- `Breakpoints.Deactivate` ignored `ICorDebugBreakpoint::Activate(FALSE)`'s HRESULT.

Martin: "Fix the breakpoint issue." Probe 126 first asked whether a removed breakpoint still stops a session.

## What was run

[`126-removed-breakpoint-smoke.cs`](../126-removed-breakpoint-smoke.cs), with
[`126-removed-breakpoint-target.cs`](../126-removed-breakpoint-target.cs): a target whose threads call `Visit` in a loop
with nothing between the calls, launched held at the load of `System.Private.CoreLib`, the first module.
- **Round 0**, at that hold: a breakpoint at `Visit`'s line, whose module has not loaded, so it is pending. It is removed
  at once; the target runs 1 s, then is paused.
- **Rounds 1 to R**: at a stop, the breakpoint is set; its first hit is taken; it is removed; the target runs 300 ms,
  then is paused.
- Every stop between a removal and the Pause stop is a hit of the removed breakpoint. `Visit`'s argument `worker` says
  on which thread.

omega (macOS 27.0.1 arm64, .NET 10.0.9, 18 cores), in a clone at `0cdab9a` (the probe, the engine unfixed) and at
`9d9dc7e` (the fix): 1 thread with 20 rounds, and 8 threads with 50 rounds.

## Results

| | 1 thread, 20 rounds | 8 threads, 50 rounds |
|---|---|---|
| `0cdab9a`, round 0 | `RemoveBreakpoint` returned false; 6,654 stops in the next second | false; 240 stops |
| `0cdab9a`, rounds | no stop after a removal | 268 Breakpoint stops in 46 of 50 rounds, none on the first hit's thread, 1 to 4 ms after the Continue |
| `9d9dc7e` | no stop after a removal; round 0's removal returned true | the same |

No deactivation failed: the engine raised no anomaly at `9d9dc7e`, which reports a failed `Activate(FALSE)`.

Records: [`126-removed-breakpoint/`](126-removed-breakpoint/), one file per run.

## What it means

**Hits made before the removal.** While the process is stopped at one thread's hit, other threads that reached the
breakpoint before the runtime suspended them have hits of their own. ICorDebug delivers each at the `Continue` after
the removal, as a `Breakpoint` callback for a breakpoint that is no longer active. With one thread there are none:
`Activate(FALSE)` takes, and the next pass through the line does not stop. Every breakpoint a `DebugSession` creates is
in its `_breakpoints` until it is removed (the four creation sites add it at once), so a hit with no entry is a hit of a
removed breakpoint.

**A pending breakpoint.** `SetBreakpointAtLine(fileHint, line)` keeps a breakpoint whose module has not loaded in
`_pending`, and binds it when the module loads. `RemoveBreakpoint` looked only at `_breakpoints`. So it returned false
(the MCP layer's "stale"), and the breakpoint bound later and stopped the session at every pass.

Neither path explains CI 49404565285. The Snapshot target's `Worker.Compute` runs on one thread, and the launch's
breakpoint was bound when it was cleared. The first explanation stays the likelier.

## The fix (`9d9dc7e`)

- `WaitForStop` resumes a Breakpoint hit with no entry, as it resumes a hit a policy declines.
- `RemoveBreakpoint` forgets a pending breakpoint, and returns true.
- `Breakpoints.Deactivate` returns `Activate(FALSE)`'s HRESULT. On a failure `RemoveBreakpoint` raises
  `UnexpectedHResult`, and removes the breakpoint all the same; a hit of it is then resumed.
- `ClearBreakpoints` removes each breakpoint, set or pending, through `RemoveBreakpoint`.

`RemovedBreakpointTest` has a test for each path. The Snapshot target gained a mode, `visit-on-threads <n>`, for the
first. At `9d9dc7e`, with the engine of `0cdab9a` put back in a commit of that clone only, both tests fail:
- the first, in its first round, at a Breakpoint stop after the removal;
- the second, at the removal of the pending breakpoint, which returned false.

At `9d9dc7e` on omega, `DrHook.Engine.Tests` had 251 passed and 3 skipped, and `DrHook.Engine.IntegrationTests` had 40
passed and 1 skipped (`OrphanedGrandchild_IsKilledWithTheJob`, Windows only).

DRHOOK.md's pitfall "The launch's initial breakpoint isn't `drhook_break_remove`-able" was out of date since the
breakpoint-tracking unification of 2026-06-27 (`LaunchBreakpointRemovableTest`). It now says what removal does.
