# Finding 123 — the PauseDuringStoppingFlood hang on the Linux x64 CI runner was not reproduced off CI in 1,160 runs and attempts; a Dispose whose Stop races the target's next exception callback returned every time

**Date:** 2026-11-30
**Status:** **RECORDED**, open. The hang is not reproduced:
- the test alone on elite (Ubuntu 26.04.1 x64, .NET 10.0.13), with and without CPU load, and in its whole suite under load: 0 of 130;
- the test alone on the Linux x64 and Linux arm64 runners (.NET 10.0.15): 0 of 400;
- probe 123, the test's sequence with its `Dispose` placed through the race it begins with, on omega and omega-ubuntu, the latter also under CPU load: 0 of 630.

## The hang

`ConcurrentPauseStopTest.AttachAndOwn_MtpTarget_PauseDuringStoppingFlood_PauseStopSurfaces` reached the suite's 120 s
limit on the test workflow's Linux x64 runner twice, in about 29 runs:
- CI run 45120151564 (2026-11-23, `64785ea3`), before the test printed a timeline;
- the first attempt of CI run 46346200592 (2026-11-30, `fa411962`). Its re-run passed.

The second's timeline (UTC):

```
03:19:25.978  MTP target started
03:19:26.048  target pid 4487
03:19:26.053  attached
03:19:26.055  first Pause: Pause
03:19:26.063  breakpoint 1 set at line 87
03:19:27.052  resumed; stop: Break
03:19:28.036  resumed; stop: Breakpoint
03:19:28.036  breakpoint removed
03:19:28.036  resumed into the flood; Pause requested
03:19:28.040  flood Pause: Pause
03:19:28.040  resumed past the Pause
03:19:28.040  Pause stop surfaced; disposing
```

The session's `Dispose` did not return in the 117 s left. The rest of the integration suite then ran in the same host,
and this test was its only failure.

What ran around it:
- `dotnet test` runs every test project of the solution at once. Mercury.Tests (03:19:09 to 03:20:40) and
  Mercury.Hosting.Tests were running beside it.
- `/tmp` was held in memory: the test workflow mounts a tmpfs there on Linux x64.
- The runtime was .NET 10.0.15.
- The test was one of the first in its host, which started at 03:19:12.

## Why `Dispose` begins in a race

Read in `DebugSession` and `CallbackPump` (`af81950`):

- **Every throw holds the target.** The test arms an exception filter that matches nothing. Every callback of every
  throw is then a stop, which `WaitForStop` resumes by itself.
- **The last Resume leaves nobody waiting.** After "resumed past the Pause" nothing waits for a stop. The target's next
  throw parks the pump, and the target is held until the debugger continues it.
- **`Dispose` of a live launched target** runs `DetachSynchronized`, then the exit request with its 2 s bound.
  `DetachSynchronized` runs `AwaitAttachEventsQueued`, `Quiesce` (`ICorDebugController::Stop`), `ContinueUntilDetached`,
  `ClearBreakpoints` and `Detach`. `Stop` and `Detach` have no bound of their own.
- **So the `Stop` races the target's next Exception callback.** On omega that callback came within 1 ms of the Resume:
  the flood's Pause lands inside the target's exception dispatch.

The target cannot end during the detach, since its next callback holds it. The race in the code's comment, "a target
that exits at the very instant of Detach", is not this one.

## What was run

1. **elite, at `ee538c0`.** The test alone, 50 times; the same with all four cores kept busy by shell loops, 50 times;
   and the whole integration suite in one host with all cores busy, 30 times, about 122 s each. 0 of 130 failed.
   - One suite run failed `WorkerTest` instead. It led to the `/proc` read fix (`79bfdb4`): a process reaped between
     the open and the read of its `/proc` stat.
   - The logs are on elite under `~/diag/hang-ee538c0*`. They are not copied here: elite did not answer ssh when this was
     written.
2. **The runners, at `91f23b3`.** `drhook-probe.yml`'s `pause-flood-loop` (CI run 46399226617) ran the test alone 200
   times on Linux x64 and 200 times on Linux arm64, each run in a test host of its own, on .NET 10.0.15. 0 of 400
   failed, at 2.0 to 2.5 s a run.
3. **Probe 123, at `af81950`.** [`123-dispose-in-the-flood.cs`](../123-dispose-in-the-flood.cs) runs the test's
   sequence against the same target, spawned as the test spawns it. Between the last Resume and `Dispose` it spins for
   0 to 1,000 µs, in steps of 50 µs, attempt after attempt in one process: 210 attempts, 10 at each delay. A watchdog
   reports any step that does not return within 30 s, with the process's own managed stacks (ADR-016 Step 0). Run on:
   - omega (macOS 27.0.1 arm64, .NET 10.0.9);
   - omega-ubuntu (Ubuntu 26.04.1 arm64, .NET 10.0.14), alone;
   - omega-ubuntu again, with its four cores kept busy by shell loops.

## Probe 123's results

The middle three columns count where the target's next Exception callback fell relative to `Dispose`'s start.

| | `Dispose` returned | no callback before or during | the callback during `Dispose` | the callback before (the pump parked) | `Dispose`, min / median / max |
|---|---|---|---|---|---|
| omega | 210 of 210 | 59 | 101 | 50 | 40 / 151 / 164 ms |
| omega-ubuntu | 210 of 210 | 71 | 104 | 35 | 10 / 39 / 72 ms |
| omega-ubuntu, cores busy | 210 of 210 | 206 | 4 | 0 | 35 / 164 / 177 ms |

- Every target ended after its session, and no attempt raised an anomaly.
- **CPU load moved the race the other way.** With the cores busy, the `Stop` reached the target before its next
  callback in 206 of 210 attempts. Busy cores starve the target, which closes the window rather than widening it.

## What this establishes

- **The runtime version is not the difference.** The runners' loop ran on 10.0.15, the version of the hung run.
- **The test alone does not hang.** 0 of 400 on the Linux x64 and arm64 runners, and 0 of 100 on elite, with and
  without CPU load.
- **The race itself returned every time.** A `Dispose` whose `Stop` comes before the target's next exception callback,
  during it, or after the pump has parked at it returned 630 of 630 times, on macOS arm64 and Linux arm64.

## Not established

- **Probe 123 on Linux x64.** elite did not answer, and on the runner the probe needs to be in the workflow (below).
- **CI's conditions together:**
  - the test early in its host;
  - Mercury's test projects running beside it;
  - `/tmp` in memory.

  The shell loops' CPU load is not that load: it starved the target.
- **Where `Dispose` was held.** No evidence from inside the CI host.

## Next (proposed, not decided)

1. Probe 123 on the six runners through `drhook-probe.yml`. On Linux x64 it runs with `/tmp` in memory and Mercury.Tests
   running beside it in a loop, as in the hung run. A hang there names its step.
2. CI's own shape: `dotnet test` of the solution, about 20 times on the Linux x64 runner.

Records: probe 123 on [omega](123-dispose-in-the-flood/omega-af81950.txt),
[omega-ubuntu](123-dispose-in-the-flood/omega-ubuntu-af81950-alone.txt) and
[omega-ubuntu with its cores busy](123-dispose-in-the-flood/omega-ubuntu-af81950-loaded.txt); the test alone on the
runners, [Linux x64](123-dispose-in-the-flood/runner-linux-x64-test-loop-91f23b3.txt) and
[Linux arm64](123-dispose-in-the-flood/runner-linux-arm64-test-loop-91f23b3.txt).
