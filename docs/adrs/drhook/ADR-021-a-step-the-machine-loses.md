# ADR-021: A Step the Machine Loses — Catch the Target with Breakpoints Beside the Step, and Say So

**Status:** Superseded — 2026-12-29 by [ADR-024](ADR-024-a-step-made-of-breakpoints.md). On Windows arm64 a step is now made of DrHook's
breakpoints alone and .NET's step is not armed, so there is no step for a guard to stand beside. The guards are out of the code: the guard
class, its tests (`GuardedStepTest`), the stop's `StepEndedByGuard` and the anomaly of that name. The two faults this ADR mended on every
platform stay mended ("An existing fault of the same kind" and "A second one" below). What follows is the ADR as it stood.

Completed 2026-12-25: at `dfbdf08c` the tests pass on all six platforms in CI (run 51748772609). Accepted the same day:
Martin approved the design, and then its change after probe 155 (decisions 3, 4 and 5, the rules beside the user's breakpoints, and
the reply's wording). Built the same day, and run on a machine that loses steps: none of
79,348 ran away, and a guard ended 24; on omega-windows, which loses none, a guard ended 0 of 54,340 (finding 154).

## The question

On some Windows arm64 machines a step now and then never comes, and the target runs on. What should DrHook do about it?

## Context

[Finding 154](../../../poc/drhook-engine/findings/154-lost-single-step.md) has the measurements. In short:

- .NET steps with the processor's single-step flag on Windows arm64, and GitHub's runner (Cobalt 100 under Hyper-V) loses that
  flag about once in a million, with neither DrHook nor .NET in play. A step was lost about once in 13,000 to 35,000.
- omega-windows (Parallels, Apple M5 Max) loses none, nor does any other platform. .NET emulates the step on Linux and macOS
  arm64, without the flag.
- After a lost step in a loop that never waits, the target answered no pause either. The user has lost the session.
- With breakpoints at the loop's other lines, no target ran away in 144,164 armings, and 12 lost steps were caught.

### Where .NET uses the flag (read in `debug/ee/controller.cpp`, v10.0.16; not observed)

1. **At a branch whose end it cannot foresee**, and at any instruction it cannot walk past (`DebuggerStepper::TrapStep`). It
   takes this way when the branch stays in the method or is not known.
2. **At a return** (`WALK_RETURN`). There it also sets breakpoints of its own at the caller, so a lost flag should do no harm.
3. **To pass over a patched instruction** (`DebuggerPatchSkip`): when the target runs on from a breakpoint that stays set, and
   inside a step from one of its own. While it does, other threads cannot suspend the thread. This fits the pause that has no
   answer. That it is the cause is not shown.

The rest of a step is .NET's own breakpoints, which do not need the flag. So a lost step is lost in the method where the thread
was at the time, and that is most often the method the step began in.

## Decision

1. **Guards.** When DrHook arms a step, it also sets breakpoints of its own, guards, at every statement of the current method
   and at every statement of the nearest caller that is the user's code. It does not need to know which comes next.
2. **A guard is not the user's breakpoint.** It is in no list and no reply, and it is taken away at the next stop, whatever
   stop that is, before the target runs again: passing over a guard would use the flag once more.
3. **Which hits count.** Only the stepped thread's, and only in the frame the step began in or its callers. Hits elsewhere are run
   on from. This holds for a step into as well: an exception filter runs in a deeper frame of its own method, and a guard there
   stopped where a plain step does not (probe 155).
4. **When a guard ends the step.** A guard and the step often end at the same place, and both stops then queue. If the step's own
   is queued (`ICorDebugController::HasQueuedCallbacks`), it is an ordinary step. If not, the guard ended it.
5. **DrHook says what it saw, not why.** The reply says that a guard stopped the target and that the step's own stop did not come,
   which happens when the machine loses the step, and now and then when it does not. It does not say "lost": probe 155 saw such
   stops on machines that lose nothing. For a step into, the reply also says that a called method may have run through.
   **Beside the user's breakpoints.** At one statement each is a breakpoint of its own, and taking one away leaves the other (probe
   155 `overlap`: 20 of 20 on omega and on omega-windows, both ways round). When both stand where a step ends, three stops queue:
   the guard's, the user's, the step's. So:
   - the queued stops at one place are one stop, and the user's breakpoint names it: its hit is counted, and its condition and log
     are used, once;
   - guards are taken away before a condition or a log is evaluated, for an evaluation runs code in the target. If the
     user's breakpoint then declines and the step is not done, they are set again before the target runs on;
   - the user sets and removes breakpoints only while the target is stopped, and then no guard is set;
   - a detach, a pause and the session's end take the guards away first.
6. **Only on Windows arm64**, on every such machine. Its name does not tell whether it loses the flag. Elsewhere a step stays as
   it is: guards cost calls at every step, and stop other threads that run the same method. The guarded step is a class of its
   own, chosen when the session starts, not a flag inside the ordinary one.
7. **Tested on every platform**, by losing a step on purpose: arm it, cancel .NET's stepper, and let the target run. The guard
   must catch it (`GuardedStepTest`).
8. **A step runs on from 10 hits that are not its own, and then its guards are taken away** and .NET's step goes on alone. Added while
   building: a step over a call that comes back to the same method, or a method other threads run, hits a guard at every statement, and
   each hit stops the whole target. Without a bound a step over a deep recursion would take minutes or hours where a plain one takes
   milliseconds. A step lost after that is not caught.
   The number was 1,000 until 2026-12-27, not measured on a machine that loses steps. There it was: passing a guard uses the flag too, and a
   thread that loses it then is stuck for ever, about once in 250,000 passes, an estimate from 3 to 4 events
   ([finding 169](../../../poc/drhook-engine/findings/169-a-thread-stuck-passing-a-breakpoint.md)). At about 10 passes that is as likely as
   a plain step's loss, 1 in 13,000 to 35,000. Approved by Martin 2026-12-27. Measured afterwards on GitHub's runner: a step over a recursion
   400 deep had no stop 1 time in 3,100 instead of 1 in 220, and took 36 ms instead of 5 s. What is left is .NET's own step, as far as was seen.
   The price is paid beside a busy thread. Where another thread runs the stepped method, its hits can use up the 10 before the stepped thread comes to a guard, and
   a step that is lost then is not caught. `GuardedStepTest`, which loses every step on purpose, met it in CI (run 52092073753, Linux x64), and in 10 of 36 runs on
   omega-ubuntu with six at once on four cores, each time after exactly 10 hits. That test's guards are given 1,000.

## An existing fault of the same kind, on every platform

When a step ends on a line where the user has a breakpoint, DrHook reports the breakpoint, and the next step reports the step's
own late stop at the same line: it does not move (probe 153's "Step where it was", 1,900 of 1,900 on omega). The rule that the queued
stops at one place are one stop mends that too, and is built for every platform. Built first, 2026-12-25: a step's end names its
stepper, and the end of a step that was given up is run on from (`DebugSession.IsCurrentStep`).

## A second one, found while building, on every platform

When a step ended on a breakpoint whose condition or log calls code in the target, and which then did not stop, the step never ended: the
evaluation runs the target, the step's own stop came meanwhile and was passed over, and the target ran on. `UnfinishedStepTest` showed it on
omega, with no guard and no lost step. Now the step's end is the stop when the breakpoint declines (`DebugSession.StepEndedHere`), and the
same rule serves a guard.

## What it does not cover

- A step out: .NET does it with a breakpoint at the caller, but it still passes over a patch when it starts from one.
- A step into whose flag is lost inside the called method: a guard catches the thread back in the caller, after the call.
- A thread that leaves by an exception to a handler further up than the nearest caller.
- A method with no PDB, where a step is one instruction and there are no statements to guard.
- A continue from a breakpoint that stays set (use 3): no target ran away there, see item 1 below.

## Other ways considered

- **Only tell the user**, after a time without a stop. It cannot tell a lost step from a slow one, and in a tight loop the
  session is lost all the same.
- **Step with DrHook's breakpoints alone**, without .NET's stepper. It would never use the flag for a branch, but DrHook would
  have to find a call's target itself, which .NET's stepper does.
- **Know the machine by name.** The next machine that loses the flag would not be on the list.

## What was shown before it was built

1. **Does the target run away from a breakpoint that stays set?** Shown 2026-12-25, run 51730009736: no. On one runner at the same
   time, 20 of 404,889 steps were lost, and a breakpoint that stayed set was hit again all 328,513 times. So a continue needs no
   guard in a loop that comes back to its breakpoint. Whether the flag was ever lost there the probe cannot tell: a target
   that ran on unharmed looks the same. A pause after such a continue was not tried.
   Open beside it: CI run 51730003997, the same day on the same kind of machine, failed a test whose breakpoint stays set and logs
   (`AHitCount_...`): fewer than three logs in 30 s. The cause is not known.
2. **Do the guards catch a lost step in each case?** Shown with probe 155 on omega and omega-windows: yes, for a step over. The
   target ran with guards alone from every place in seven walks through branches, loops, a switch, a return, recursion, an
   iterator, an exception and a method another thread runs: every walk reached its end. 431 and 432 stops were where a plain step ends;
   22 on each were later, at most at the next statement: after a return the plain step stops inside the calling statement, and a
   guard stands at the next. A step into went over the call and stopped after it.
3. **What does a guarded step cost?** On omega-windows 7 ms with some 50 guards and 36 ms with 350, where a plain step takes 1 to
   2 ms; on omega 10 and 20 ms, where a plain step takes 3 to 5 ms.
4. **Does `HasQueuedCallbacks` tell a lost step from an ordinary one?** No, not always. The guard came first 838 times on omega and
   843 times on omega-windows, and the step's own stop was not queued 7 and 9 times, though neither machine loses steps. It was so where
   an exception was caught, in a recursion whose deeper hits had been run on from, and, on omega-windows only, twice in the method that
   another thread runs. Hence decision 5.

5. **To be tested as it is built:** a guard's hit on another thread that is still queued when the guard is taken away is run on from,
   and is never taken for a user's breakpoint: `ICorDebugBreakpoint` addresses are reused after a release (seen in probe 155). A queued
   hit holds its breakpoint until it is delivered (`shimcallback.cpp`, v10.0.16), so its address is not reused before that.

## Consequences

- A step on Windows arm64 ends at a stop where the guards reach, also when the machine loses it, and the user is told that a guard
  stopped it.
- Steps there take some tens of milliseconds at most in a method of 350 statements.
- The fault itself stays: it is below .NET.
