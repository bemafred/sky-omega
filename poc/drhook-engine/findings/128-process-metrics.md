# Finding 128 — process metrics at a stop, and a target whose GC waited on the debugger after a continue

**Status:** OPEN — measured on omega (macOS 27.0.1 arm64, .NET 10.0.9, 18 cores) only, 2026-12-15. The metrics are not
restored yet; how to read the GC numbers is a decision not yet made.

## The question

DRHOOK.md promised that every step, continue and pause response carries the target's working set, private bytes, thread
count, GC heap size and collection counts, with deltas from the previous capture. Under netcoredbg the responses carried
the first three, read with `System.Diagnostics.Process`, and never the GC numbers. Since the switch to DrHook.Engine at
1.8.1 they carry a placeholder (`e82cacc` made the text say so). Before restoring them: what each way of reading gives at a
stop, at what cost, and what the reading does to the target.

## The probe

`128-process-metrics-smoke.cs [stops] [no-eval]`, with `128-process-metrics-target.cs`. Each beat the target keeps 16 MB
more, starts one more sleeping thread, collects, reads its own numbers into locals, and reaches its marker. One more
thread counts in a tight loop, `while (true) counting.Count++;`, so that the probe can see whether the target's other
threads run while it evaluates. At each stop the probe reads the BCL's `Process` for the target, the target's own numbers
from its locals, and evaluates `GC.CollectionCount(0, 1, 2)` and `GC.GetTotalMemory`; then a Pause stop.

## Observed

### The BCL's `Process`

- It reads a stopped target in 0 to 3 ms. Its working set matched the target's own `Environment.WorkingSet` within
  1.1 MB at every stop, and its thread count the target's own within one.
- `PrivateMemorySize64` read 0.0 MB at every stop: on macOS the BCL gives no private bytes. Linux and Windows are not
  measured.
- At a Pause stop it reads as at any other.

### Func-eval

- `GC.CollectionCount(0)`, `(1)` and `(2)` completed at every breakpoint stop and equalled the counts the target had
  read itself just before, in 0 to 33 ms a call.
- `GC.GetTotalMemory(false)` through `TryEvalStaticCallInt` threw: the int argument does not fit the bool parameter. That
  is the probe's construction, not a fact about the method.
- **The target's other threads run while an eval runs.** The spinning thread's count rose by 2.1 M and 4.3 M across the
  four evals of the first stop, and by 0.2 to 0.5 M across those of later stops. A func-eval in every response would let
  the whole target run at every stop, and a breakpoint another thread hits during the eval could come in place of its
  `EvalComplete`.
- At a Pause stop, `TryEvalStaticCallInt` threw `NullReferenceException`: `Eval.CreateEval` reads the vtable of the stop's
  thread, and a Pause stop names none.

### A target that stopped making progress after a continue

- After a breakpoint stop and a `Resume`, the target sometimes made no progress: no callback came, not even the
  `CreateThread` its next beat makes within 50 ms, and no stop. Without evals: 3 of 8 runs, then 1 in 10 and 1 in 6 runs
  in the runs that sampled it. With evals: 1 of 2 runs. A Pause got no stop within 15 s in 2 further runs.
- How long: 34.4 s and about 34 s, ending by themselves; 5.2 s and about 15 s, each ending as `sample` read the target's
  threads; once more than 60 s, when the probe's watchdog ended it.
- The target alone, with no debugger, ran its 60 beats in 4 s, 6 runs of 6.
- `sample` of a stalled target (record `omega-stall-target-sample.txt`): its main thread in `GC.Collect` →
  `GCHeap::GarbageCollectGeneration` → `ThreadSuspend::SuspendEE`, alternating `SuspendAllThreads` with `RestartEE`. In
  release/10.0's `threadsuspend.cpp`, `SuspendEE` calls `RestartEE` only in one branch, taken when a debugger is attached
  and `g_pDebugInterface->ThreadsAtUnsafePlaces()` is nonzero: "the debugger has stopped at least one thread at an unsafe
  place ... we have to wait for the debugger to decide what it wants to do", and it tries again.
- So after DrHook's `Continue`, the runtime's debugger inside the target still counted a thread as stopped at an unsafe
  place, and the target's GC waited for the debugger, which had already let it go. The probe's own stacks, sampled for
  1 s from the end of a 15 s stall (record `omega-stall-probe-stacks.txt`), show its pump thread waiting for a callback
  (410 samples) and then, once the target went on at 16 940 ms, within that second, parked at the next stop (193): the
  debugger held nothing while the target stood still.

## Not known

- Which thread held `m_threadsAtUnsafePlaces` raised after the `Continue`, and why. The holders in `debugger.cpp` and
  `controller.cpp` that raise it lower it again in each path read so far.
- Whether the stall needs the thread spinning with no call: every run had it. Probe 129 answered it: no. It needs a
  thread started beside the GC, under a debugger ([finding 129](129-gc-stall.md)).
- Whether it is DrHook's doing or the runtime's with any debugger. Rider, the oracle on macOS, has not been tried.
- The BCL's private bytes on Linux and Windows, and every number here on any other platform.
- Whether `ICorDebugProcess5::EnumerateHeapRegions` gives the GC heap by generation at a stop without running target code.
- Whether an eval with the other threads suspended (`ICorDebugThread::SetDebugState`) keeps them from running.

## Records

`128-process-metrics/`:

- `omega-evals-run-1.txt`, `omega-evals-run-2.txt`: the probe with evals, 4 stops; run 1 stalled 34.4 s.
- `omega-no-evals-8-runs.txt`: an earlier version of the probe (stalls waited 15 s, no stacks), without evals, 8 runs.
- `omega-stall-ended-by-sample.txt`: a stall the 5 s wait found; it ended 70 ms after `sample` began on the target.
- `omega-stall-target-sample.txt`: that `sample` of the target, 2 s.
- `omega-stall-probe-stacks.txt`: a stall at 15 s, with the probe's own managed stacks.
