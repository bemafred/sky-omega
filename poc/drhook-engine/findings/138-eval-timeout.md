# Finding 138 — a getter that did not return left its evaluation outstanding, and the session said what was not so

**Status:** FIXED 2026-12-22 (ADR-020) — observed on omega (macOS 27.0.1 arm64), omega-ubuntu and omega-windows, .NET
10.0.16. After the fix the tests pass on all three.

## How it was found

[Finding 137](137-unfinished-step.md) left it open: a func-eval that timed out is the other thing that refuses a detach
(`CORDBG_E_DETACH_FAILED_OUTSTANDING_EVALS`), and it had not been tried. Martin put it plainly: the targets a debugger is
for are flawed, and a getter that never returns is such a flaw. Finding it is the session's job; it must stay truthful
and end cleanly when it does. Probe 138 tried it: a breakpoint whose condition calls a getter that never returns, then
each way a session ends. Its records are in [`138-eval-timeout/`](138-eval-timeout/README.md).

## What was seen

A condition's getter had 10 s. When it had not returned, the engine asked `ICorDebugEval::Abort`, did not look at its
result, released the eval and reported a condition fault. Nothing waited for the abort.

| Getter | What happened |
|---|---|
| spins for ever | The abort ended it about 0.5 s later: three exception stops, then `EvalComplete`. Nobody waited for them, so the session's next stop was the abort's own, a stray `evalComplete` |
| sleeps, or waits for a lock, for ever | No abort ended it (`Abort` and `ICorDebugEval2::RudeAbort` both said `S_OK`): the eval stayed outstanding, and `drhook_detach` was refused (`0x80131C18`) and left the target halted. `drhook_stop` crashed the debugger worker on Linux and macOS (`ExitProcessWorkItem`), or replied `detachRefused` |
| spins in a `finally` block | As a sleep: an abort waits for a `finally` to end |
| returns after 15 s | The abort took effect when it returned |
| native code (P/Invoke) | Aborted within 10 ms on Linux and macOS, where the abort's signal makes the call return; not on Windows |
| 1 s, while another thread hits a breakpoint | The other thread's stop was taken as the eval's end: `conditionError` with that thread's frame, and the eval left outstanding |

The reply said `conditionError`, a stop, with no frame, while the target ran on. Halting the target during the eval
(`ICorDebugController::Stop`) works, and the eval thread's frames say where the getter is; on Windows they came back
empty for a thread waiting in native code. The runtime's abort waits 0.5 s for the thread and counts that wait's end as
success (`Debugger::FuncEvalAbort`, release/10.0), so its `S_OK` says nothing.

The timeout was handled in eight places, one shared routine and seven copies of it, one of which did not abort at all.
By the code it had been so since conditions came (ADR-010).

Step 1 also tried letting a target go without a detach. A debugger that dies with no detach preserves no target: on
Windows the target dies with it; on Linux and macOS a running target is held at its next debugger event, at once for a
program whose threads start and end, and with DrHook's GC monitor at its next collection. No debugger can take it over
afterwards ([finding 106](106-worker-process.md)).

## The change (ADR-020)

- **One routine runs every eval** (`DebugSession.RunEval`). Each setup keeps the runtime's HRESULT (`EvalStatus.Refused`).
- **A getter that does not return is a finding, told with where.** The session halts the target, reads the eval thread's
  frames, and asks for the abort. On Windows the frames of a thread whose newest frame is native are read through its
  chains (`Frames.WalkManagedFrames`). The tests read `get_Sleeps @ Program.cs:33` there.
- **An abort is followed to its end**, for 2 s: the abort's exception stops are its own. `EvalStatus.Aborted`; the thread is
  back where the eval began, and a condition's stop is `conditionError` there, its `Detail` naming the getter and its line.
- **An eval the abort does not end is held** (`EvalStatus.Held`, `DebugSession.HeldEvaluation`). The target stays halted, a
  logpoint's stop surfaces, and each reply carries `heldEvaluation` with the ways on. A step, another evaluation and a
  capture are refused. A continue runs the target, and the eval's end, if its code returns, is told at that stop.
- **The endings.** A launched target with an eval held is killed at its `drhook_stop`, and the reply says why. An attached
  target's `drhook_stop` and any `drhook_detach` are refused; `drhook_kill` ends the target. An in-process host that
  disposes such a session leaves the target attached and keeps the session's objects (`TargetLeftHeld`).
- **Another thread's stop during an eval is passed over and told** (`passedOver`, `DebugSession.TakePassedOverStops`).
- **A held stop shows where its thread is.** The session is then at a halt, which names no thread, so its frames and its
  variables are read from the held thread: the evaluated code, `[evaluation]`, and the code it interrupted.
- **`EvaluationNotReturnedTest`**: seven tests on the flawed target `DrHook.Engine.IntegrationTargets.Flawed`, through the
  engine and through the worker's session. They pass on omega, omega-ubuntu and omega-windows. With the abort not asked,
  a foreign stop taken as the eval's end and a held eval's end not told, four of the first six failed, and the test host crashed with
  SIGSEGV (exit 139) as the old code's outstanding eval had.

## What using it showed (2026-12-22)

The tests passed, and then the change was used through the MCP tools on the flawed target. The endings were as decided:
the launched target was killed at its stop, the attached one refused stop and detach and ended at `drhook_kill`, with no
anomaly. The replies had five defects, fixed the same day:

- **The held stop had no frame**, `currentState` being "(no frame)" with an empty stack, and `drhook_locals` gave 0
  variables with nothing said. The reply now has the held thread's frames, and the variables say whose they are (`frame`).
- **A stack ended where its chain did.** `ICorDebugFrame::GetCaller` stays within a chain, and an evaluation has one of its
  own, so the breakpoint's line was missing below the getter. The walk now goes through every chain. It was
  so at each stop, not only at a held one: in a comparison that libc's `qsort` called back, the old walk gave
  `FromNative` alone, and the new one gives `FromNative ← qsort ← CallsNative ← Main`. `StackThroughNativeCodeTest`
  holds it.
- **The getter was there twice**, the second time with no line: the runtime's own frame for an evaluation
  (`STUBFRAME_FUNC_EVAL`) gives the evaluated method's token. It is `[evaluation]` now.
- **`passedOver` had a line for each hit**, 19 the same for a getter of 1 s, and no bound. A stop at one place is now one
  entry with its count, and at most 32 places are named.
- **One fault was logged twice**, and a log message's fault was told as a condition's. It is logged once, `isFault`, and
  the stop's `detail` says which of the two could not be evaluated.

A second look through the tools, after those fixes, showed one more. `drhook_locals` named the held thread's frame,
`Thread.Sleep`, and gave no variable, where its argument was expected. The argument reader took the first failed read for
the end of the list. In optimized code `ICorDebugILFrame::GetArgument` answers `CORDBG_E_IL_VAR_NOT_AVAILABLE`
(0x80131304) both for a parameter that is no longer kept and for one past the last; in debug code the latter is
`E_INVALIDARG`. So one parameter given up hid every one after it, in any optimized code. The method's declared parameters
say how many there are: each is told now, and one that cannot be read is marked `notAvailable`, as is such a local. The
dashboard showed it as `null`. `UnavailableVariableTest`, on a method optimized from its first call: the old reader gave
no parameter, the new one both.

## Not done

- Whether a `drhook_pause` stop shows, on Windows, the frames of a thread waiting in native code: a Pause stop names no
  thread, and `drhook_snapshot` reads the stacks another way.
- A target that does not halt within 5 s when the getter has not returned is held with `Halted: false`: the reply says
  so, and the target runs on. It was not seen.
