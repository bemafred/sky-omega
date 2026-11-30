# Finding 122 — drhook_stop and drhook_kill end a launched target as ADR-016 6.2 and 6.3 decided, and DrHook stays usable; each kill reported a WorkerSilentBreak that was not a fault, fixed

**Date:** runs and record 2026-11-30
**Status:** **RECORDED** on omega (macOS 27.0.1 arm64, .NET 10.0.9), omega-ubuntu (Ubuntu 26.04.1 arm64, Microsoft's
.NET 10.0.14 in `~/.dotnet`), omega-windows (Windows 11 26200 arm64, .NET 10.0.15) and elite (Ubuntu 26.04.1 x64,
Microsoft's .NET 10.0.13): probe 122 at `cc2052f`, 10 rounds of nine sessions on each, 90 sessions; RESULT(0) on all
four. drhook-mcp was built at the probe's commit, whose DrHook source is `39abbda`'s. After the fix for the false
`WorkerSilentBreak` (`05b7503`), probe 122 at `7986124` on omega, omega-ubuntu and omega-windows: RESULT(0), 90 of 90
each, and no anomaly on a kill ([After the fix](#after-the-fix-7986124)). On the six GitHub runners at `91f23b3` (CI run
46399245038, .NET 10.0.15): RESULT(0), 90 of 90 each, and no anomaly on a kill ([On the runners](#on-the-runners-2026-11-30)).

## Why

ADR-016's list of what its decisions rest on that is not measured had "probe 112's owned path, and `drhook_kill`
itself (6.2, 6.3)":

- Probe 112 asked attached targets to end.
- 6.2 decided the ordinary end of a target DrHook launched: detach, synchronized, then the platform's catchable request.
  A target still alive 2 s later is left running and reported, not killed.
- 6.3 decided `drhook_kill`: stop the target within a short bound, then kill it while it is stopped.

Both were built on 2026-11-20 (`SessionEndTest`), and neither had been run through drhook-mcp against targets with
and without their own shutdown code.

## What was run

[`122-owned-end.cs`](../122-owned-end.cs) is an MCP client of drhook-mcp, as probe 121 is: one drhook-mcp, a worker per
session.

**The target** is [probe 122's](../122-owned-end/Target/Program.cs), probe 112's target made a project for
`drhook_launch`. It floods: one thread starts and joins empty threads, so the debugger is always dispatching. It writes
what its shutdown did to a marker file. It has four kinds:
- `handler` cancels the request and its flood, and returns 0;
- `default` has no handler;
- `host` is a Generic Host;
- `refuses` cancels the request and floods on to its 60 s cap.

The request is SIGTERM on Linux and macOS and CTRL+BREAK on Windows (6.4); each handler is on the one its platform
gets.

**Each round has nine sessions**, each launched to a breakpoint in the flood:
- `drhook_stop` while running (the breakpoint cleared and the target continued for 1 s), for all four kinds;
- `drhook_stop` while stopped at the breakpoint, for `handler`, `default` and `host`;
- `drhook_kill` of the `handler` target while running, and while stopped.

The `refuses` target, once `drhook_stop` has left it running, is ended by `drhook_kill` without a session.

The probe's header has the hypothesis for each session.

## The first run (omega, one round)

- Both kills raised one `WorkerSilentBreak`: "_resume.Take threw InvalidOperationException with stop pending", and,
  for the running target, "with Pause stop pending".
- `refuses` failed the probe's own check, which split the anomaly text at ", " and so took its one
  `TargetStuckAtDispose` for two.
- The record runs expect the anomaly, and the check now compares anomaly kinds, not their text.

## Results

| | omega | omega-ubuntu | omega-windows | elite |
|---|---|---|---|---|
| sessions as predicted | 90 of 90 | 90 of 90 | 90 of 90 | 90 of 90 |
| stop, `handler` | exited 0, "signal cancelled" | the same | the same | the same |
| stop, `default` | killed by SIGTERM | killed by SIGTERM | exited `0xC000013A` | killed by SIGTERM |
| stop, `host` | exited 0, "stopping service-stopped host-stopped" | the same | the same | the same |
| `drhook_stop`'s time, these three kinds | 17–85 ms | 16–49 ms | 13–80 ms | 67–214 ms |
| stop, `refuses`: left running at | 2,039–2,050 ms | 2,036–2,046 ms | 2,007–2,092 ms | 2,086–2,115 ms |
| then `drhook_kill` without a session | SIGKILL, 27–31 ms | SIGKILL, 21–26 ms | exit −1, 15–27 ms | SIGKILL, 167–198 ms |
| `drhook_kill`, running or stopped | stopped, SIGKILL, 335–351 ms | stopped, SIGKILL, 329–352 ms | stopped, exit −1, 336–608 ms | stopped, SIGKILL, 503–552 ms |

Facts that hold in every session, on every machine:

- **Stopping a target held at a breakpoint** ends it as stopping a running one does. The detach deactivates the
  breakpoint, the target runs on, and it gets its request.
- **Every kill was `killedWhile: stopped`**, 80 of 80. The running target paused within 6.3's 2 s bound each time, and
  its handler never ran (no marker).
- **The anomalies were as predicted.** `refuses` raised exactly one, `TargetStuckAtDispose`; each kill raised exactly
  one, `WorkerSilentBreak`; no other session raised any.
- **Every target was gone** within 5 s of its session's end.
- **Every next session started and succeeded:** 360 sessions in four drhook-mcp processes.

The `default` kind's end differs by platform:
- On Linux and macOS, SIGTERM without a handler ends the program by the signal, and its `ProcessExit` handler did not
  run. The same happened on omega without a debugger, where the shell reported it as 143.
- On Windows, CTRL+BREAK without a handler gives `0xC000013A`, as in probe 112.

A Windows kill reads as exit code −1 (`0xFFFFFFFF`). DrHook kills through `Process.Kill` (`KillThroughOs`), which on
Windows is `TerminateProcess` with that code. The probe recorded it and did not predict it.

## The WorkerSilentBreak on a kill is not a fault

Read in `DebugSession` and `CallbackPump` (`39abbda`):

- `Abandon` finds the pump parked at a stop (`IsParked`). A running target is paused first, and a held one is already
  stopped. It kills the target through the operating system, then calls `Dispose`.
- `Dispose`, for a target that has ended, disposes the pump before anything else. It does not continue the stop the pump
  is parked at, on purpose: a `Continue` would send the gone target a request that waits for an answer (finding 105).
- Disposing the pump completes the queue the parked worker waits on. The worker's `Take` throws, and the worker
  reports `WorkerSilentBreak`: Expected "caller consumes stop and Resumes", "The stop is lost" (its comment).

Here the caller did consume the stop, and the target is dead, so nothing is lost. The anomaly reports a substrate
fault where there is none, on the path the operator takes when something is already wrong.

6.3's list of what is reported names debugger lost, worker suspected, worker discarded and target left held. It does
not name this. The same false report would follow any end of a target while the pump is parked at its stop, whoever
ends it.

## After the fix (`7986124`)

`05b7503` reports `WorkerSilentBreak` only while the target lives: at the three places that report it, the pump asks
`_targetEnded`, the operating system's answer, first. Three new pump tests check it:
- a breakpoint stop parked when the target has ended reports nothing at `Dispose`;
- so does a Pause stop;
- a stop parked while the target lives still reports one `WorkerSilentBreak`.

With the check undone, the first two fail. All 253 engine tests pass (3 skipped), and DrHook's integration suite passes
on omega in a clone at `7986124`, 36 of 37 (1 Windows-only skip).

Probe 122 at `7986124` expects no anomaly on a kill. On omega, omega-ubuntu and omega-windows: RESULT(0), 90 of 90 each,
no `WorkerSilentBreak` in any session, and every other fact as at `cc2052f`. elite was not run again; Martin was
upgrading it to 1.9.1.

## On the runners (2026-11-30)

Probe 122 at `91f23b3`, whose DrHook source is `7986124`'s, 10 rounds of nine sessions on the six GitHub runners (CI run
46399245038, `drhook-probe.yml`, .NET 10.0.15):

| | Linux x64 | Linux arm64 | macOS x64 | macOS arm64 | Windows x64 | Windows arm64 |
|---|---|---|---|---|---|---|
| result | RESULT(0) | RESULT(0) | RESULT(0) | RESULT(0) | RESULT(0) | RESULT(0) |
| sessions as predicted | 90 of 90 | 90 of 90 | 90 of 90 | 90 of 90 | 90 of 90 | 90 of 90 |
| `drhook_stop`'s time, `handler`, `default`, `host` | 30–97 ms | 36–74 ms | 36–765 ms | 55–386 ms | 24–74 ms | 31–71 ms |
| stop, `refuses`: left running at | 2,053–2,065 ms | 2,047–2,068 ms | 2,139–2,307 ms | 2,064–2,212 ms | 2,023–2,040 ms | 2,014–2,051 ms |
| then `drhook_kill` without a session | 60–96 ms | 61–72 ms | 52–211 ms | 32–389 ms | 34–52 ms | 31–64 ms |
| `drhook_kill`, running or stopped | 364–386 ms | 364–371 ms | 408–822 ms | 393–598 ms | 333–360 ms | 348–412 ms |
| the probe, in all | 199 s | 101 s | 240 s | 102 s | 109 s | 117 s |

Every fact the machines showed held on each runner:
- `handler` exited 0 with "signal cancelled", and `host` exited 0 with "stopping service-stopped host-stopped".
- `default` was killed by SIGTERM on Linux and macOS, and exited `0xC000013A` on Windows.
- Every kill was `killedWhile: stopped`, 120 of 120. It read as SIGKILL on Linux and macOS, and as exit code −1 on
  Windows.
- The only anomalies were the ten `TargetStuckAtDispose` of `refuses` on each runner. No kill reported a
  `WorkerSilentBreak`.
- Every target was gone within 5 s of its session's end, and every next session started.

macOS x64 started all 90 of its sessions. On the same runner, probe 121 could start no session after its first round's
own-host session ([finding 121](121-test-run-end.md#on-the-runners-2026-11-30)). Probe 122 has no such session, so this
neither confirms nor rules out that session as the cause.

## What this establishes

- On macOS arm64, Linux arm64, Windows arm64 and Linux x64, 6.2's ordinary end of a launched target works as decided,
  360 of 360, running or held at a breakpoint:
  - a detach, then the platform's request;
  - the end read from the operating system;
  - a target that refuses is left running at the 2 s bound and reported, and `drhook_kill` without a session ends it.
- 6.3's `drhook_kill` stops a flooding target before it kills it, 80 of 80 on the four machines, in 0.33 to 0.61 s.
- Each kill also reported a `WorkerSilentBreak` that did not mean what it said. Since `05b7503` it reports none, on the
  three machines run again.
- On the six GitHub runners, macOS x64 and Windows x64 among them, the same at `91f23b3`: 540 of 540 sessions, 120 kills
  all `killedWhile: stopped` in 0.33 to 0.83 s, and no anomaly on a kill.

## Not established

- A target that does not stop within 6.3's 2 s bound, so `killedWhile: running`. No target here failed to pause.
- `drhook-mcp` exiting with a target left running (6.2 leaves that open).
- Attached targets ended by `drhook_kill`. Every target here was launched.

## Next (proposed, not decided)

1. ~~Report no `WorkerSilentBreak` when the pump's parked stop ends with its target.~~ Done in `05b7503` (above).
2. ~~The runners, through `drhook-probe.yml`.~~ Done (above).
3. ADR-016: 6.2 and 6.3's "not measured", from this finding.

Records: [omega](122-owned-end/omega-cc2052f.txt), [omega-ubuntu](122-owned-end/omega-ubuntu-cc2052f.txt),
[omega-windows](122-owned-end/omega-windows-cc2052f.txt), [elite](122-owned-end/elite-cc2052f.txt); after the fix:
[omega](122-owned-end/omega-7986124.txt), [omega-ubuntu](122-owned-end/omega-ubuntu-7986124.txt),
[omega-windows](122-owned-end/omega-windows-7986124.txt); the runners at `91f23b3`:
[Linux x64](122-owned-end/runner-linux-x64-91f23b3.txt), [Linux arm64](122-owned-end/runner-linux-arm64-91f23b3.txt),
[macOS x64](122-owned-end/runner-macos-x64-91f23b3.txt), [macOS arm64](122-owned-end/runner-macos-arm64-91f23b3.txt),
[Windows x64](122-owned-end/runner-windows-x64-91f23b3.txt),
[Windows arm64](122-owned-end/runner-windows-arm64-91f23b3.txt).
