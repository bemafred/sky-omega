# ADR-021: A Step the Machine Loses — Catch the Target with Breakpoints Beside the Step, and Say So

**Status:** Proposed — 2026-12-25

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

## Decision (proposed)

1. **Guards.** When DrHook arms a step, it also sets breakpoints of its own, guards, at every statement of the current method
   and at every statement of the nearest caller that is the user's code. It does not need to know which comes next.
2. **A guard is not the user's breakpoint.** It is in no list and no reply, and it is taken away at the next stop, whatever
   stop that is, before the target runs again: passing over a guard would use the flag once more.
3. **Which hits count.** Only the stepped thread's. For a step over, only in the frame the step began in or its callers: a
   deeper call of the same method runs on.
4. **Telling a lost step from a slow one.** A guard and the step often end at the same place, and both stops then queue. If the
   step's own is queued (`ICorDebugController::HasQueuedCallbacks`), it is an ordinary step. If not, the step was lost.
5. **DrHook says so.** The stop is a step's, with a field that says that the machine lost the step and a guard caught it, and an
   anomaly is recorded. For a step into, the target may have run through the called method, and the reply says that too.
6. **Only on Windows arm64**, on every such machine. Its name does not tell whether it loses the flag. Elsewhere a step stays as
   it is: guards cost calls at every step, and stop other threads that run the same method. The guarded step is a class of its
   own, chosen when the session starts, not a flag inside the ordinary one.
7. **Tested on every platform**, by losing a step on purpose: arm it, cancel .NET's stepper, and let the target run. The guard
   must catch it.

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

## To be shown before this is Accepted

1. **Does the target run away from a breakpoint that stays set?** Shown 2026-12-25, run 51730009736: no. On one runner at the same
   time, 20 of 404,889 steps were lost, and a breakpoint that stayed set was hit again all 328,513 times. So a continue needs no
   guard in a loop that comes back to its breakpoint. Whether the flag was ever lost there the probe cannot tell: a target
   that ran on unharmed looks the same. A pause after such a continue was not tried.
2. **Do the guards catch a lost step in each case?** Probe 155, with the step cancelled on purpose: a branch, a loop's end, a
   return to the caller, a call stepped into, recursion, a handler, and another thread in the same method.
3. **What does a guarded step cost** in a method of a few hundred statements, and with other threads running through it?
4. **Does `HasQueuedCallbacks` answer reliably** when the guard and the step end at the same place?

## Consequences

- A step on Windows arm64 ends at a stop where the guards reach, also when the machine loses it, and the user is told.
- Steps there are slower, by an amount that item 3 measures.
- The fault itself stays: it is below .NET.
