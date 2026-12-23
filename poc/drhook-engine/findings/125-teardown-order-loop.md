# Finding 125 — TeardownOrderTest's 120 s hang: about once in 1,700 launches on omega-ubuntu, the target's SYNC_COMPLETE takes a transport message id while the runtime's debugger transport is still opening and is never sent, so mscordbi never reports CreateProcess and DrHook's cleanup waits for ever in ICorDebugController::Stop

**Date:** 2026-12-12 to 2026-12-14
**Status:** **RECORDED**, closed. The cause is in the .NET runtime's debugger transport, not in DrHook. It is not
reported upstream, by Martin's decision (below).

## The failure

`TeardownOrderTest.Stop_OfAnOwnedTargetAtABreakpoint_DetachesBeforeAskingTheTargetToExit` reached the suite's 120 s
limit once:
- on the test workflow's Linux arm64 runner, CI run 48956074871 (`eba1f21`, 2026-12-12);
- with Mercury.Tests running beside it.

It passed in every other CI run on every runner. Its 16 earlier CI failures were all on Windows, 2026-11-20 to 22,
before `98416b5`. The test prints nothing, so the run does not say which step held it.

## What was run

[`125-teardown-order-loop.cs`](../125-teardown-order-loop.cs) runs the test's own calls, `EngineSteppingSession.LaunchAsync`
and `StopAsync`, against the same snapshot target started the same way. Each attempt makes a new session, one after
another in one process, as the test host runs session after session.

Each attempt checks what the test checks:
- the launch stops at the breakpoint;
- the target's exit-request handler writes `attached=False`.

When a step outlives 30 s, a watchdog prints the events since the step began and the process's own managed stacks
(ADR-016 Step 0). From `8a3e5db` it also reads the target from outside: its threads, its mapped libraries and its
debugger pipes from `/proc`. From `957a39f` it then asks the target's runtime for a full dump.

| | commit | attempts | hung | launch, min / median / max | stop, min / median / max |
|---|---|---|---|---|---|
| omega (macOS 27.0.1 arm64, .NET 10.0.9) | `ad6a96d` | 400 | 0 | 543 / 578 / 1,108 ms | 26 / 38 / 45 ms |
| omega-ubuntu (Ubuntu 26.04.1 arm64, .NET 10.0.14), run 1 | `ad6a96d` | 360 | at attempt 360 | | |
| omega-ubuntu, run 2 | `957a39f` | 1,000 | 0 | 16 / 24 / 42 ms | 30 / 38 / 75 ms |
| omega-ubuntu, run 3 | `957a39f` | 1,000 | 0 | 17 / 24 / 47 ms | 31 / 39 / 45 ms |
| omega-ubuntu, run 4 | `957a39f` | 1,000 | 0 | 16 / 24 / 54 ms | 29 / 38 / 45 ms |
| omega-ubuntu, run 5 | `957a39f` | 48 | at attempt 48 | | |
| Linux x64 runner (.NET 10.0.16), Mercury.Tests beside it | `957a39f` | 400 | 0 | 21 / 33 / 183 ms | 27 / 33 / 143 ms |
| Linux arm64 runner, Mercury.Tests beside it | `957a39f` | 400 | 0 | 17 / 23 / 271 ms | 32 / 35 / 216 ms |
| macOS arm64 runner | `957a39f` | 400 | 0 | 543 / 719 / 1,782 ms | 35 / 144 / 280 ms |
| macOS x64 runner | `957a39f` | 400 | 0 | 573 / 850 / 1,703 ms | 26 / 97 / 834 ms |

- **The hang rate.** omega-ubuntu hung 2 times in 3,408 attempts. The runners (CI run 49214542253) and omega had
  0 hangs in 2,000.
- **Mercury.Tests beside the probe.** On the Linux runners, no run of it ended within the probe's 31 to 32 s.
- **Windows** does not run this probe.
- **Targets counted as still running.** At `ad6a96d`, omega counted one target still running right after its stop
  (attempt 72), and omega-ubuntu's run 1 counted one too (attempt 354). An ended target the session has not yet reaped
  still answers `kill(pid, 0)`. `8a3e5db` gives it a second before counting it.

## The first hang (omega-ubuntu, run 1)

Attempt 360's launch saw no setup stop in 10 s. Its cleanup's detach then saw no CreateProcess callback from mscordbi in
5 s (the `DetachBeforeAttachEvents` anomaly at +15 s), and blocked in Quiesce (`ICorDebugController::Stop`).

The target was dumped only after the probe had ended. It was held in runtime startup for its debugger: EEStartup →
`SystemDomain::PublishAppDomainAndInformDebugger` → `Thread::WaitSuspendEventsHelper`. Its transport thread was back in
`TwoWayPipe::WaitForConnection`, which is the aftermath of the debugger's exit.

## The second hang, read while both processes were alive (omega-ubuntu, run 5)

At the hang, the watchdog had the target's runtime write a full dump through the target's diagnostics socket.

The watchdog then blocked, and the probe never ended by itself. Its next step was a 5 s capture of the target's managed
stacks, but that bound covers only the asynchronous part of `StackInspector.CaptureAsync`; its synchronous part never
returned against the held target. So the debugger process and its target stayed held, about 35 hours.

With Martin's word, the debugger process was then read from outside too:
- gdb could not attach: omega-ubuntu has Yama `ptrace_scope` 1 and no passwordless sudo.
- So `dotnet-dump collect -p` had the debugger's own runtime write a full dump.

Symbols for libcoreclr, libmscordbi and libdbgshim came from Microsoft's symbol server by build id. The stacks were walked
by frame pointers with the arm64 pointer-authentication bits masked ([`fpwalk.py`](125-teardown-order-loop/fpwalk.py)).

**The target (pid 1864135).**
- **Its threads.** The main thread is in EEStartup → `PublishAppDomainAndInformDebugger` → `WaitSuspendEventsHelper`.
  Its debugger (RC) thread is idle in `DebuggerRCThread::MainLoop`. Its transport thread reads in `TwoWayPipe::Read`. The
  finalizer waits for the thread-store lock.
- **Its debugger state.** It is stopped for its debugger: `m_stopped` 1, `m_trappingRuntimeThreads` 1, and
  `g_CORDebuggerControlFlags` 0x200, `DBCF_ATTACHED`.
- **It built and sent SYNC_COMPLETE.** Its RC thread's send buffer holds `DB_IPCE_SYNC_COMPLETE` (0x102) for this pid.
  `m_stopped` is set only on the way to sending it, and `m_unrecoverableError` is 0: no send failed.
- **Its transport.** It is `SS_Open`, with next message id 9 and last id seen 8. Its send queue is empty, so the debugger
  acknowledged every id through 8.
- **The two events it received**, `ATTACHING` (0x21a) and `ASYNC_BREAK` (0x200). The source handles `ATTACHING` as an
  async break: the target traps its threads and sends `SYNC_COMPLETE`. A later `ASYNC_BREAK`, arriving while it is
  already trapping, does nothing.
- **Two message headers on its transport thread's live stack.** The last one sent is `MT_WriteMemory`, id 8, replying to
  the debugger's id 6, last seen 5. The last one received is `MT_Event` `ASYNC_BREAK`, id 8, last seen 8.

**The debugger (pid 1863173).**
- **Its threads.** DrHook's main thread waits in `CordbProcess::StopInternal`, the Quiesce of the launch's cleanup.
  mscordbi replaces the caller's timeout with `INFINITE`. mscordbi's RC event thread is idle in its 2 s wait; in .NET 10
  it waits only on its own control event. Its Win32 event thread is idle in `DbgTransportPipeline::WaitForDebugEvent`.
  Its transport thread reads. DrHook's callback thread is idle.
- **Its process.** `m_initialized` 1, `m_stopRequested` 1, `m_synchronized` 0, `m_syncCompleteReceived` 0.
- **Its shim** holds one queued managed event, `ShimProxyCallback::QueueCreateProcess`'s `CreateProcessEvent`. It was never
  dispatched: the queue is flushed after a sync complete.
- **Its transport,** shared by the event channel and the pipeline, is `SS_Open`, with next id 9 and last id seen 8.
- **Its event ring has head and tail at 1 and nothing pending.** Slot 0 holds this target's `CREATE_PROCESS` (0x14d),
  the last event the pipeline read. Slots 2 to 4 hold events of pid 1864035, the previous attempt's target: memory reused.
  So the debugger's transport received one event from this target in the whole session, and never a `SYNC_COMPLETE`.
- **Its send queue** holds `ATTACHING` (id 7, last seen 7) and `ASYNC_BREAK` (id 8, last seen 8). Neither is
  acknowledged, because the target has sent nothing since.

**The pipes.** Only the two processes held them, one end each: the debugger fd 186 and 189, the target fd 11 and 14.
Neither side had reconnected. Both were empty, and both transport threads were blocked reading.

## Why the SYNC_COMPLETE was never sent

The runtime's transport (`dbgtransportsession.cpp`, release/10.0, and the same in main) forms a session in four steps:
1. Under its state lock, it sends every message already on its send queue.
2. It releases the lock.
3. Under the lock again, it moves the session from `SS_Opening` to `SS_Open`.
4. Its comment says the first step comes first "otherwise a racing send could sneak in ahead".

The window is between steps 2 and 3:
- A `SendMessage` there sees `SS_Opening`. It takes the next message id and queues the message without sending it.
- Nothing sends that queue again; only a resync would.
- When the other side later acknowledges a higher id, `FlushSendQueue` discards the message as delivered. Acknowledgement
  is the highest id seen.

The ids fit a `SYNC_COMPLETE` sent in that window:
- **The target's sends.** At startup it sends `CREATE_PROCESS` and then traps its threads, and its RC thread sends
  `SYNC_COMPLETE` as soon as they are trapped. If `SYNC_COMPLETE` fell in the window, `CREATE_PROCESS` came before it,
  so it was queued too and sent at step 1. `CREATE_PROCESS` took id 1 and arrived; `SYNC_COMPLETE` took id 2 and was
  never sent.
- **The replies.** The target's replies to the debugger's requests 1 to 6 then carry ids 3 to 8. The reply left on its
  transport stack is id 8 to request 6, that offset.
- **The rest.** The debugger saw the highest id 8 and acknowledged it, so the target's queue is empty. One event reached
  the debugger. The target's sends were all made before it received `ATTACHING`, its id 7.

The rest follows from what each side then waits for:
- mscordbi waits for a sync complete before it dispatches CreateProcess.
- The target, stopped, waits for mscordbi.
- DrHook's launch sees no stop in 10 s and no CreateProcess in 5 more. It then detaches. The detach's Quiesce calls
  `Stop`, which sends `ASYNC_BREAK`, which the trapped target ignores. `Stop` waits for ever.

## What this establishes

- **The hang is the runtime's.** A `SYNC_COMPLETE` the target sent was never written to the pipe. It happens in a session's
  first moments, so a launch, and only while debugging.
- **DrHook's part is its unbounded wait.** When no CreateProcess comes, the launch's cleanup detaches, and the detach's
  `Stop` has no bound: mscordbi forces `INFINITE`. A launch that meets the race holds its caller for ever. That is
  consistent with the CI run's 120 s: 10 s, then 5 s, then no end.
- **It is rare.** 2 in 3,408 on omega-ubuntu, 0 in 2,000 elsewhere.
- **The debugger's leaked pipe descriptors are not involved.** The .NET 10 `TwoWayPipe` never closes its descriptors and
  opens them without `O_CLOEXEC`, so the debugger keeps 2 per session and every later target inherits them. But:
  - only the two processes held the hung target's pipes;
  - the hangs came after 47 and 359 sessions;
  - runs of 1,000 reached 2,000 leaked pipe descriptors without hanging.

## Not established

- **That this window is the whole cause.** On 2026-12-21 an attach made while the target's runtime was held, which should have
  kept every send out of the window, still had launches hang ([finding 134](134-launch-hang-rate.md)).
- **That CI's hang was this race.** CI's hang left no record. Only its time matches.
- **The window itself was not observed.** It is read from the source and fits every id and state in both dumps. The
  transport's message log and counters exist only in debug builds of the runtime, so the missing write was not seen
  directly.
- **Why omega-ubuntu.** Two hangs are too few to compare rates between machines.

## Decision

Martin, 2026-12-14, on reporting it to dotnet/runtime:

> No. Our goal is not to harden dotnet/runtime. It occurs while debugging. It is very infrequent. Most likely not a
> practical problem. Although we might find it on other configurations if we tried, for us it would be a waste of time
> and resources. We found it through extensive probing. I suggest we move on.

The held pair was then ended on his word. The probe and then the target each ended on SIGTERM; the target left its pipes
and diagnostics socket in `/tmp`. Probe 125's watchdog bound is not fixed.

Records: probe 125 on [omega](125-teardown-order-loop/omega-ad6a96d.txt); on omega-ubuntu,
[run 1](125-teardown-order-loop/omega-ubuntu-ad6a96d.txt) and its
[target's stacks](125-teardown-order-loop/omega-ubuntu-ad6a96d-target-stacks.txt), runs
[2](125-teardown-order-loop/omega-ubuntu-957a39f-1.txt), [3](125-teardown-order-loop/omega-ubuntu-957a39f-2.txt),
[4](125-teardown-order-loop/omega-ubuntu-957a39f-3.txt) and [5](125-teardown-order-loop/omega-ubuntu-957a39f-4.txt) (its
end includes createdump's lines from the debugger's dump), and run 5's dumps read with gdb: the target's
[stacks](125-teardown-order-loop/omega-ubuntu-957a39f-target-stacks.txt) and
[values](125-teardown-order-loop/omega-ubuntu-957a39f-target-values.txt), the debugger's
[stacks](125-teardown-order-loop/omega-ubuntu-957a39f-debugger-stacks.txt) and
[values](125-teardown-order-loop/omega-ubuntu-957a39f-debugger-values.txt); the runners,
[Linux x64](125-teardown-order-loop/runner-linux-x64-957a39f.txt),
[Linux arm64](125-teardown-order-loop/runner-linux-arm64-957a39f.txt),
[macOS arm64](125-teardown-order-loop/runner-macos-arm64-957a39f.txt) and
[macOS x64](125-teardown-order-loop/runner-macos-x64-957a39f.txt). The dumps themselves stay on omega-ubuntu under
`~/diag`.

**2026-12-23, on .NET 11.0.1:** probe 143 met the same hang on omega-ubuntu, at the 22nd launch of its process: no first stop, the target idle
before `main`, and the cleanup in `ICorDebugController::Stop`. The transport was not read, so that it is this cause is a reading. Dump:
`omega-ubuntu:~/diag/p143-hang/target-100148-net11.dmp`. Looked for the same day, 3 of 3,878 launches there did not start. DrHook's cleanup no longer waits for
ever: [finding 146](146-a-target-that-does-not-answer-the-detach.md).
