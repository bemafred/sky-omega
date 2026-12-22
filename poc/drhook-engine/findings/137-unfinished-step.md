# Finding 137 — a session ended during an unfinished step left an attached target frozen, and said it ran on

**Status:** FIXED 2026-12-21 — observed on omega (macOS 27.0.1 arm64, .NET 10.0.16). After the fix the tests pass on omega,
omega-ubuntu and omega-windows.

## How it was found

The test for [finding 136](136-step-in-an-optimized-module.md) failed as it should, on a step that never ended, and then the
test host died with SIGSEGV in mscordbi (`ExitProcessWorkItem::Do`) when the session was disposed.

## What was seen

With DrHook's own tools, in a Debug build: stop at a line that calls a method, set a breakpoint inside that method, step over
the call. The breakpoint stops the target, and the step has not completed. Then end the session.

| Ended with | What happened |
|---|---|
| `drhook_stop`, a launched target | The debugger worker crashed: `workerDiscarded`. Before it, `Detach` returned `0x80131C19` and `Terminate` `0x80131C15` |
| `drhook_detach`, an attached target | The reply said "the attached target keeps running". The target was **halted for good**: no CPU time in 5 s, its threads in `Thread::WaitSuspendEventsHelper`, and SIGTERM unanswered |

`0x80131C19` is `CORDBG_E_DETACH_FAILED_OUTSTANDING_STEPPERS`. `CordbProcess::IsReadyForDetach` (process.cpp, release/10.0)
refuses while any stepper is outstanding, and a stepper is outstanding until its step completes. DrHook's comments said that
could not be so at a stop, "a stepper is consumed by the StepComplete that produced the stop". That holds only when the step
itself made the stop.

It needed no breakpoint either: a step over anything slow, and the session ended while it ran, did the same.

The same leftover step had a second effect. A `drhook_continue` from the breakpoint inside the call stopped where the old
step ended, and not at the next breakpoint.

By the code it has been so since steps came to the engine (1.8.1, 2026-05-23). While a step was one IL instruction it could hardly be
interrupted. Since 2026-12-15 it runs a whole line, its calls included.

## The change

- The session keeps its last stepper and cancels it (`ICorDebugStepper::Deactivate`, which does nothing to a completed one)
  before a detach, at a continue, and before the next step. A stop that DrHook resumes by itself, such as a logpoint, leaves
  the step running.
- `DebugSession.DetachRefused` keeps the refusal of a detach, and `drhook_stop` and `drhook_detach` then answer
  `status: detachRefused` with the target's pid, instead of saying that it runs on. With the cancel taken out, both did.
- `UnfinishedStepTest`: six tests. Before the change four failed, two of them by crashing the test host. The two that passed
  are a target that ends inside a step and a kill during one.
- The step's own reply said "Step 1 complete" when the breakpoint had stopped it, which was seen after the fix, with DrHook's
  own tools (2026-12-22). It now says the step did not complete, and which stop came first. A seventh test in
  `UnfinishedStepTest` holds that, through the worker's session; it failed on the old wording.
- The same tools after the fix: `drhook_stop` ended a launched target with SIGTERM, and an attached target, detached, ended
  on SIGTERM; no anomaly.

## Not done

A func-eval that timed out is the other thing that refuses a detach (`CORDBG_E_DETACH_FAILED_OUTSTANDING_EVALS`).
`EvalStatus.TimedOut` leaves one, since `Abort`'s result is not waited for. By the same rule the session then ends as above;
it has not been tried. The reply would now say so.
