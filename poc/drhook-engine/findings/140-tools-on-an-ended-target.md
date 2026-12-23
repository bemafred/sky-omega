# Finding 140 — a target that had ended was not told as ended, and a new breakpoint in it crashed the debugger

**Status:** fixed 2026-12-23. Seen on omega (macOS 27.0.1 arm64, .NET 10.0.16). It is in 1.11.0.

## What was seen

A small program that ends with exit code 3, through the live drhook-mcp.

| The tool asked next | The target ended while it ran, after `drhook_continue waitForBreakpoint=false` | The target was killed from outside at a breakpoint |
|---|---|---|
| `drhook_locals` | "0 variables", with no word that the target had ended | "Object reference not set to an instance of an object" |
| `drhook_break_source` | the debugger worker crashed: `workerDiscarded` | the same |
| `drhook_launch` | refused: "A stepping session is already active" | not tried live |

How the target ended was told only when the next tool was a continue, a step, a pause or `drhook_stop`. The crash of the first case, from macOS's
report: `SIGSEGV` at `0x2a8` in `pthread_mutex_lock`, called by `CordbProcess::EnumerateAppDomains`.

## Why

- A new source breakpoint lists the target's modules, and that begins with `ICorDebugProcess::EnumerateAppDomains`. The address says
  that mscordbi locked a mutex through a null pointer. So the call was not refused on a process that had ended.
- `DebugSession` refused every call on ICorDebug once the debugger was *lost*. For a target that had *ended* it had no such guard.
- The end was a stop like any other: given once, to whoever waited. An evaluation could take it, and the session then
  waited for a stop that could not come. drhook-worker kept an end that came while nobody waited, but only a
  continue, a step and a pause looked for it.
- At a stop, mscordbi delivers the target's exit only after a resume. A target killed there has ended, and the debugger
  has not said so. The operating system has.

## What changed

- Every operation of `DebugSession` that would call ICorDebug first asks the operating system whether the target has ended, and is
  then refused with `TargetEndedException`. The teardown's detach is not: it is what makes mscordbi release the callback (finding 66).
- `DebugSession.End` tells the end for as long as the session is there, and `WaitForStop` returns it at once, every time.
- A condition or a log message whose getter ends the target gives `ProcessExited`, with the getter in its detail. A policy that
  reads a target killed meanwhile gives the end too, not a fault.
- drhook-worker asks for the end before every tool. The tool then does nothing and answers with how the target ended,
  whichever tool it is. `drhook_launch` too: the ended session's console output and logs are there to drain, and
  a launch would empty them. The next launch works.

## Checked

`EndedTargetTest`: the engine after an exit, after a kill at a stop, and after a getter that ends the target; and fifteen cases
through drhook-mcp's supervisor and a worker. Without the worker's question all fifteen fail. Without the engine's
guard the test host itself dies with `SIGSEGV`.

## Not closed

A target can end in the moment between the question and the call. The crash is then possible, and the worker's process
contains it (ADR-016 6.7): drhook-mcp answers `workerDiscarded`, and the next launch works.
