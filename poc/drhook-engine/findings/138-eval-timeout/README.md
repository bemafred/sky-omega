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
