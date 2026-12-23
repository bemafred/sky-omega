# Finding 143 — on .NET 11, a trace asked of a runtime that a debugger holds can hang its diagnostics and end the debug session

**Status:** DrHook avoids it for its own target since 2026-12-23. The fault is in the runtime, and not reported upstream. Seen on
omega (macOS 27.0.1 arm64), .NET 11.0.1.

## What was seen

A target stands at a breakpoint, `drhook_snapshot`'s `StackInspector` asks its runtime for an EventPipe session, gives up after its
bound of 10 s, and the debugger continues the target.

| | .NET 10.0.16 | .NET 11.0.1 |
|---|---|---|
| The request while the target is held | not answered | the session opens, and is not stopped |
| The next request, once the target runs | answered in under 1 s, 3 of 3 | not answered in 4 of 5, for the 50 s they were asked again |
| A target that allocates and starts threads, continued after the request | ran to its end, 4 of 4 | the debugger was lost at the continue in 3 of 4 |
| The same target with no such request | not run | ran to its end, 2 of 2 |

## Why

Two of the target's threads ran into a patch of the runtime's own debugger while the process was held, and still waited 10 s after
the continue, in `Thread::WaitForDebugSuspendHelper`: the diagnostics server's thread, in `ep_start_session` → `provider_invoke_callback`,
and the thread that writes the trace, in `stop_session` → `provider_invoke_callback`. The server has one thread, so nothing more is
answered. Their stacks are in
[`143-snapshot-of-a-held-runtime/omega-net11-threads.txt`](143-snapshot-of-a-held-runtime/omega-net11-threads.txt).

Why the continue does not release them, and why the debugger is lost in some runs, is not known. Nothing in the request is DrHook's
own: any tool that opens an EventPipe session should do the same to a .NET 11 process that stands in a debugger. That is a
reading, tried with DrHook only.

## What changed

- `drhook_snapshot` does not ask a target that this session's debugger holds at a stop. It answers `heldAtAStop` at once, with the ways
  to go on.
- Its description says not to ask a process that another debugger holds. DrHook cannot see that from outside.
- DrHook's own monitor (ADR-019) was already safe: it opens before the runtime runs managed code, or before the attach, and closes after the detach.

## Not closed

- A breakpoint can stop the target while a snapshot of it is being taken. The snapshot then ends as not answering
  (`ATargetThatIsHaltedDuringTheCapture_EndsTheSnapshotToo` passes on both), and what that leaves in a .NET 11 runtime was not measured.
- Linux and Windows: not measured.
