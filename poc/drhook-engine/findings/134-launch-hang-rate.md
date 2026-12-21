# Finding 134 — the monitor does not make launches that never stop more frequent, and attaching while the runtime is held does not end them

**Status:** OBSERVED — on omega-ubuntu (Ubuntu 26.04.1 arm64, .NET 10.0.14, 4 cores), 2026-12-21. Why a launch still hangs
with the attach made while the runtime is held is not known.

## The question

Finding 125: on omega-ubuntu about 1 launch in 1,700 never gives a stop, because the target's runtime loses a message
while its debugger transport opens. ADR-019's monitor, built on 2026-12-21, holds the runtime in dbgshim's startup callback
and opens an EventPipe session there, which changes the timing of that moment. The same day two launches on Linux gave
no stop: one in the integration suite on omega-ubuntu, and one of probe 131's on the Linux x64 runner. Does the monitor
make it more frequent?

## The probe

`134-launch-hang-rate-smoke.cs [attempts] [case]` launches a target that ends at once, in turn "plain" (no hold), "held"
(the callback held for nothing) and "monitor" (the engine's `GcMonitor` opened in the hold), and waits 10 s for the
entry-module hold. The first launch without a stop ends the process, since a later launch in it blocks too.

## Observed

| | plain | held | monitor |
|---|---|---|---|
| First run, the engine as built (55c6a87), 3 processes until each was stuck | 0 of 693 | 1 of 692 | 3 of 692 |
| Long mixed runs, the same engine | 5 of 3,880 | 4 of 3,875 | 1 of 3,871 |
| Long mixed runs beside them, the attach made while the runtime is held | 3 of 3,936 | 2 of 3,933 | 0 of 3,931 |
| Processes of 60 launches, the engine as built | | | 0 of 2,880 |
| Processes of 60 launches, the attach made while the runtime is held | | | 0 of 2,880 |

- **The monitor does not make it more frequent.** In the long runs 1 launch of 7,802 with it hung, and 14 of 15,624
  without it. The first run had looked otherwise, 3 against 0, and was read as a cause at first; it was too small.
- **The rate is finding 125's:** 10 of 11,626 launches on the engine as built, about 1 in 1,200.
- **A process's age is not needed.** The hangs came at launches 7 to 2,245 of their process.
- **Ubuntu's own .NET build, not Microsoft's.** These runs were started over ssh with the `dotnet` on the PATH there, Ubuntu's
  package (`/usr/lib/dotnet`, 10.0.14). Finding 125's ran on Microsoft's build. Launches hang on both. The two were not
  compared.
- **The suite's hang was finding 125's.** The target of the integration test that hung was still held two hours later:
  no work done, its debugger thread idle, its transport thread waiting for a debugger to connect. Its dump is kept on
  omega-ubuntu (`~/diag/finding134-hung-launch-4056139.dmp`, sha256 `61d56075…`), not yet read further.

## Attaching while the runtime is held

On Windows DrHook attaches while dbgshim's callback holds the target's runtime (finding 111). On macOS and Linux it lets the
runtime go on, and attaches at the same time. By finding 125's reading the message is lost when the target sends it in the
instant its transport opens. The target has its transport and its helper thread before it waits in the callback
(`debugger.cpp`, `Debugger::Startup`), and an attach waits until the transport is open (`dbgtransportpipeline.cpp`,
`DebugActiveProcess`). So an attach made in the hold should have opened the transport while the target could send
nothing, and ended the hangs.

It did not: 5 of 11,800 launches hung with it. Against 10 of 11,626 beside it, a split at least so uneven comes by chance in
1 of 7. So finding 125's reading is incomplete, or these hangs have another cause as well. The change was taken out again
(record `attach-while-held.diff`); it passed the unit tests and the integration suite on omega.

## Not known

- Where a launch hangs that was attached while its runtime was held. Finding 125 read both processes' memory; that was
  not done here.
- The rate on other machines. The Linux x64 runner had one hang in probe 131's 35 launches there, with a session from the
  environment.

## Records

`134-launch-hang-rate/omega-ubuntu-long-mixed-runs.txt`: the long runs of both engines, without their progress lines; a
process cut off at the time limit is counted to its last 50 rounds. The first run's output was not kept: its counts are
those read while it ran. `134-launch-hang-rate/attach-while-held.diff`: the change that was tried.
