# ADR-020: An Evaluation the Target Does Not Return From — Report Where It Is Held, Abort What Can Be, End the Session Cleanly

**Status:** Completed — 2026-12-22: at `68ec67a` the tests pass on all six platforms in CI (run 51179038844). Proposed and
accepted the same day; Martin: 1.11.0 waits for this ("Yes"), and "a debugging session
is intended to find flaws gracefully". Martin first chose (c) for an attached target; step 1 falsified its premise the same
day, and he then chose (b), and decision 7 as recommended ("Yes").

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

### What is established (probe 138 and its step 1, 2026-12-22; omega, omega-ubuntu, omega-windows; runtime 10.0.16)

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
- **A getter that returns after the timeout ends as aborted.** For `Late` (15 s) the abort waited until the sleep
  returned; then the same three exception stops and `EvalComplete` came, with the thread back at the breakpoint, on all
  three platforms.
- **Whether an eval can be aborted is not known before trying.**
  - A getter in native code (P/Invoke `sleep(3)`) was aborted within 10 ms on Linux and macOS, where the abort's signal
    made the call return into managed code. On Windows (`Sleep`) it was not.
  - A getter that spins inside a `finally` block was not aborted on any of the three: an abort waits for a `finally` to end.
- **On Windows the frames of a thread waiting in native code are not read.** For `Late` and `Native` the eval thread's
  stack came back empty. The engine's walk starts at the thread's active frame, and a thread whose newest frame is native
  has none; on Linux and macOS the same walk gave `Thread.Sleep ← Holder.get_Late`. Through the thread's chains they are
  read (step 2): on omega-windows the held eval of a getter in `Thread.Sleep` showed `Holder.get_Sleeps @ Program.cs:33`.
- **A stop of another thread during an eval is taken for the eval's failure.** While a condition's getter ran (1 s),
  another thread hit its breakpoint. The reply was `conditionError` with the other thread's frame, and the eval was left
  outstanding, so the next `drhook_stop` was refused its detach. On all three platforms.
- **While such an eval is pending the target runs.** Its other threads go on.
- **A debugger that ends without detaching** (its process killed) preserves no target:
  - On Linux and macOS a target that is stopped stays halted. One that runs is held at its next debugger event:
    - a thread that started and ended held it at once, with no eval in it;
    - with DrHook's GC monitor, its next GC held it too: the monitor's EventPipe thread ends when its stream breaks.
    [Finding 106](../../../poc/drhook-engine/findings/106-worker-process.md) saw running targets held within seconds, and
    read it so. Step 1's native sample of a held target shows it: a thread ending in `Debugger::DetachThread`, waiting for
    the debugger that is gone, and every other thread waiting for it. Without such an event, a target ran on, and with
    its debugger gone no debugger can take it over (finding 106).
  - On Windows the target dies with its debugger, eval or not (finding 106: the Win32 debugging API).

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
   - **Attached, and `drhook_detach` of a launched one:** refused, choice (b) below. The reply names the held thread,
     where it is held, and the ways on: `drhook_continue` (the getter may return) or `drhook_kill`.

6. **Flawed targets are part of the tests.** Getters that sleep, wait for a lock and spin, for a condition, a logpoint and
   each way a session ends, on all six platforms in CI.

7. **A stop of another thread during an eval is passed over and told** (Martin, 2026-12-22). DrHook continues
   it and waits on for the eval; the reply names each stop passed over, its thread, where, and how many times it came. A
   breakpoint hit inside the evaluated code is passed over the same way. Holding such a stop for later would need a
   session that keeps several stops at once, which ADR-018 (Proposed) asks about.
   *Changed by [ADR-023](ADR-023-an-evaluation-runs-alone.md) (2026-12-31):* the other threads stand still during an eval, and a
   stop that comes meanwhile is kept and has its turn. A stop is passed over and told only as that ADR's last resort.

## The choice for an attached target whose eval cannot be aborted: (b), Martin's

DrHook cannot detach. The target's thread is held in the getter, and DrHook's eval put it there.

- **(a) Let go without detaching.** Resume the target and end the debugger.
- **(b) Refuse to end.** `drhook_stop` and `drhook_detach` say why. The way on is `drhook_continue` (the getter may return)
  or `drhook_kill`.
- **(c) (a) on Linux and macOS, (b) on Windows.**

Martin chose (c) on 2026-12-22, on the premise that a target let go on Linux and macOS runs on. Step 1 falsified it: it is
held at its next debugger event, at once for a program whose threads start and end, and no debugger can take it over.
So letting go preserves no target on any platform: (a) and (c) end it, (c) by leaving it frozen.

Chosen: **(b) on every platform** (Martin, 2026-12-22), and for `drhook_detach` of a launched target too, whose promise is
to leave it running. The reply names the held thread, where it is held, and the two ways on.

## Consequences

- Every installed DrHook has the crash and the frozen target. 1.11.0 carries the fix.
- The session gains a state it did not have: a target with an eval held in it. The state is told in every reply until it
  ends.
- An in-process host (the integration suite, the probes) cannot end a process to let go. There, letting go keeps the
  ICorDebug objects alive until the host ends: releasing them while the target lives crashed the debugger in probe 138.

## Not known

- Whether the frames of a thread a `drhook_pause` stops in native code are lost on Windows the same way.

## Implementation steps

1. **Probe 138 extended** (done 2026-12-22): a getter that returns after 15 s, native code, a `finally` block, a stop of
   another thread, and a debugger that dies under a running target.
2. **Decisions 1 to 3** (done 2026-12-22): the one routine (`DebugSession.RunEval`) and the abort followed to its end,
   with tests on the flawed target `DrHook.Engine.IntegrationTargets.Flawed`.
3. **Decisions 4, 5 and 7** (done 2026-12-22): the held state, the endings, the passed-over stops, the replies;
   `EvaluationNotReturnedTest`, seven tests through the engine and the worker's session.
4. **[Finding 138](../../../poc/drhook-engine/findings/138-eval-timeout.md)**, DRHOOK.md (the evaluation pitfall, the
   flawed target), the tools' descriptions (done 2026-12-22). The tests pass on omega, omega-ubuntu and omega-windows, and
   DrHook's whole suite on omega. CI on all six (decision 6): green at `68ec67a`, run 51179038844.
5. **Used through the MCP tools** (2026-12-22), on the flawed target: the endings were as decided, and the held stop's reply
   lacked its frames and variables. Fixed the same day; finding 138 lists what it showed.
