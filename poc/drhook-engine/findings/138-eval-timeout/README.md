# Probe 138's records

Each file is one run of `138-eval-timeout.cs` (`<getter>-<ending>[-<mode>].txt`), its output as printed.

| Directory | Engine | What it adds |
|---|---|---|
| `omega-f7303e5` | f7303e5, as released | the behaviour today: 4 getters × 3 endings, launched |
| `omega-2c21444-abort-rudeabort` | scratch 2c21444: on a timeout, `Abort`'s HRESULT, a 5 s wait for the eval's end, then `ICorDebugEval2::RudeAbort` and 5 s more | whether either abort ends the eval |
| `omega-2c21444-attach-vanish`, `omega-ubuntu-2c21444`, `omega-windows-2c21444` | the same | attached targets, a second heartbeat thread, and a debugger that kills itself (`vanish`) |
| `omega-halt-frames-abort-followed` | scratch, not committed: on a timeout, `ICorDebugController::Stop`, the eval thread's frames, `Abort`, then `Continue` and every stop until the eval ends or 4 s pass | where the getter is held; whether an aborted eval brings its thread back |

The scratch commits are on omega in `~/diag/probe126` (branch `eval-timeout`). omega-windows's `Sleeps-vanish-attach` and
`Fast-vanish-attach` were run apart, with the target's end read by PowerShell; their lines are in ADR-020's context.

## Step 1 (ADR-020), 2026-12-22

Engine: scratch b0bca18 and 7a3f51f (`~/diag/probe126`, branch `eval-timeout`): on a timeout, `ICorDebugController::Stop`,
the eval thread's frames, `Abort`, then `Continue` and every stop until the eval ends or 8 s pass. The target's side thread
does, every 20th beat, what `P138_EVENT` says: a full GC (the default), a thread started and ended, or an exception.

| Directory | What it adds |
|---|---|
| `step1-omega`, `step1-omega-ubuntu`, `step1-omega-windows` | `Late` (returns after 15 s), `Native` (P/Invoke sleep), `SpinsInFinally`, and `Slow` (1 s) with a breakpoint on another thread (`foreign`) |
| `step1-debugger-death` | a running target whose debugger kills itself (`vanish`), with no eval (`None`) or a held one (`Sleeps`): `gc`, `thread` or `exception` every second, with the monitor (`monitor1`) or with the target's diagnostics server off (`monitor0`); one native sample (`sample` on macOS) of a frozen target |

Not kept: two Ubuntu runs at the wrong commit (a leftover script in the clone blocked the checkout), and runs that another
run's cleanup cut short (its pattern also matched the probes; fixed to match the target's own argument). That cleanup
also ended `omega-Sleeps-gc-monitor1`'s and `omega-ubuntu-gc-monitor1`'s targets before their last look, which is why
their state reads `''`. `omega-exception-monitor0` is no control: the exception stopped the target before the debugger
died.
