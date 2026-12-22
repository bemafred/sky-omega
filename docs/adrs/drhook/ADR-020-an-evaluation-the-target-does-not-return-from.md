# ADR-020: An Evaluation the Target Does Not Return From — Report Where It Is Held, Abort What Can Be, End the Session Cleanly

**Status:** Proposed — 2026-12-22. Martin: 1.11.0 waits for this ("Yes"), and "a debugging session is intended to find
flaws gracefully".

## The question

A breakpoint condition such as `holder.Waits == 1` makes DrHook call the getter in the target (a func-eval), for at most
10 s. What should DrHook do when the getter does not return?

Martin, 2026-12-22: "this is actually intentionally bad code we are running. Flawed code. A debugging session is intended
to find flaws gracefully. In my experience, debugging has two purposes: understanding running code without guessing in
order to verify — a complement to tests — and finding bad code so it can be fixed."

So a getter that never returns is not a failure of the debugger. It is a flaw in the target, found, and DrHook should
report it as one. It should report where it is, and stay truthful and usable afterwards.

## Context

### What DrHook does today

On a timeout the engine calls `ICorDebugEval::Abort`, does not look at its result, releases the eval and reports a
condition fault. Nothing waits for the abort to end. The timeout is handled in eight places: one shared routine
(`RunToComplete`, with 11 callers) and seven copies of it inline, one of which (`TryEvalStaticCall`) does not abort at all.
Since conditions came (ADR-010), every installed DrHook has done this.

### What is established (probe 138, 2026-12-22; omega, omega-ubuntu, omega-windows; runtime 10.0.16)

The target: getters that sleep for ever (`Sleeps`), wait for a lock another thread holds for ever (`Waits`), and spin
(`Spins`).

- **The eval stays outstanding after the timeout, in every case**, and ICorDebug refuses to detach while it is
  (`CORDBG_E_DETACH_FAILED_OUTSTANDING_EVALS`, 0x80131C18), as it did for an unfinished step
  ([finding 137](../../../poc/drhook-engine/findings/137-unfinished-step.md)). Then:
  - `drhook_stop` crashed the debugger on macOS and Linux, or replied `detachRefused`;
  - `drhook_detach` replied `detachRefused` (since 033f46f) and left the target halted;
  - a continue waited over 2 minutes, or reported a stray `evalComplete` stop.
- **The reply was false.** It said `conditionError`, a stop, with no frame, while the target ran.
- **Where the getter is can be read.** Halting the target during the eval (`ICorDebugController::Stop`) works, and the
  eval thread's frames say where it is held:
  - `Thread.Sleep ← Holder.get_Sleeps, line 34`;
  - `Monitor.Enter ← Holder.get_Waits, line 35`;
  - `Holder.get_Spins, line 36`.
- **Code that runs can be aborted.** For `Spins`, `Abort` raised its exception in the getter about 0.5 s later. Three
  exception stops followed, then `EvalComplete`, with the thread back at the breakpoint. Continued through, the session
  was at a real stop again and ended cleanly.
- **A wait cannot be aborted.** For `Sleeps` and `Waits`, neither `Abort` nor `ICorDebugEval2::RudeAbort` ended the eval
  within 5 s each, on all three platforms. Both returned `S_OK`. The runtime's abort waits 0.5 s for the thread and counts
  its timeout as success (`Debugger::FuncEvalAbort`, release/10.0).
- **While such an eval is pending the target runs.** Its other threads go on.
- **A debugger that ends without detaching** (its process killed):
  - on Linux and macOS, a target that runs then runs on, and answers SIGTERM; one that is stopped stays halted;
  - on Windows, the target dies with it, eval or not
    ([finding 106](../../../poc/drhook-engine/findings/106-worker-process.md): the Win32 debugging API).

## Decisions

1. **One way to run an eval.** Every func-eval goes through one routine: create it, call, continue, wait, and on its
   timeout what follows here. Its result keeps the runtime's HRESULT, so a refused eval, such as
   `CORDBG_E_ILLEGAL_AT_GC_UNSAFE_POINT`, is told as itself and not as "setup failed". A timeout is documented as "did
   not return in time", not as a deadlock.

2. **A timeout is a finding, told with where.** On the timeout DrHook halts the target, reads the eval thread's stack, and
   asks for an abort. The reply names the expression, the limit, and the stack:
   "`holder.Waits` did not return within 10 s: it waits in `Monitor.Enter`, `Holder.get_Waits`, line 35."

3. **An aborted eval brings its thread back.** DrHook continues through the abort's exception stops to the eval's end, for
   at most 2 s (about 0.5 s was measured). The session is then at a real stop at the breakpoint, with its frames. For a
   condition the stop is reported there as `conditionError`, with the finding of decision 2.

4. **An eval that cannot be aborted is said to be held, and the session knows it.**
   - The target stays halted, and the reply says the eval thread is held in the getter, where, and that DrHook could not
     abort it.
   - While it is held, another eval or a step on that thread is refused, with the reason.
   - `drhook_continue` runs the target. If the getter returns later (a lock is freed), DrHook takes the eval's end and
     reports a stop: the thread is back at the breakpoint.
   - A logpoint's eval that times out is handled the same way: the target is halted and the stop reported, not resumed,
     since its thread is held.

5. **A session with a held eval ends without a crash, and says how it ended.**
   - **Launched (`drhook_stop`):** the target is killed. It is DrHook's own, and ICorDebug cannot detach from it. The
     session then ends as on any target's exit. The reply says why it was killed.
   - **Attached, and `drhook_detach` of a launched one:** for Martin; see the open choice below.

6. **Flawed targets are part of the tests.** Getters that sleep, wait for a lock and spin, for a condition, a logpoint and
   each way a session ends, on all six platforms in CI.

## The open choice (Martin's): an attached target whose eval cannot be aborted

DrHook cannot detach. The target's thread is held in the getter, and DrHook's eval put it there.

- **(a) Let go without detaching.** Resume the target and end the debugger.
  - On Linux and macOS the target runs on, its thread held for good.
  - On Windows the target dies.
- **(b) Refuse to end.** `drhook_stop` and `drhook_detach` say why. The way on is `drhook_continue` (the getter may return)
  or `drhook_kill`.
- **(c) (a) where the target survives it (Linux, macOS), (b) on Windows.**

Recommended: **(c)**. It keeps a borrowed process alive wherever the platform allows, and never ends one implicitly. The
reply names the held thread either way.

## Consequences

- Every installed DrHook has the crash and the frozen target. 1.11.0 carries the fix.
- The session gains a state it did not have: a target with an eval held in it. The state is told in every reply until it
  ends.
- An in-process host (the integration suite, the probes) cannot end a process to let go. There, letting go keeps the
  ICorDebug objects alive until the host ends: releasing them while the target lives crashed the debugger in probe 138.

## Not known

- Whether a held eval, once its getter returns after an abort was asked, ends as aborted or as complete. Step 1 asks.
- How the abort behaves on a thread held in native code (P/Invoke), or in a finally block.

## Implementation steps

1. **Probe 138 extended**, with a getter that returns after 15 s, and evals that time out in native code.
2. **Decisions 1 to 3:** the one routine and the abort followed to its end, with tests on flawed targets.
3. **Decisions 4 and 5:** the held state, the endings, the replies; tests per ending.
4. **Findings 138 and on**, DRHOOK.md (the evaluation section, the lifecycle pitfalls), the tools' descriptions; checks on
   omega, omega-ubuntu and omega-windows, then CI.
