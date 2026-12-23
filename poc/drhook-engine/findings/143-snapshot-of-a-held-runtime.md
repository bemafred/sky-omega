# Finding 143 — on .NET 11, closing a trace connection to a runtime that a debugger has held for some seconds can cost the debugger its session

**Status:** DrHook no longer closes one, since 2026-12-23. The fault is in the runtime, and not reported upstream. **This finding was corrected
twice that day.** It first gave the request itself as the cause. Then it said that a connection cut within 3 s did no harm: it does, when the
hold goes on.

## What was seen first

A target stood at a breakpoint, `drhook_snapshot`'s `StackInspector` asked its runtime for an EventPipe session, gave up after its bound of
10 s, and the debugger continued the target. On omega (macOS 27.0.1 arm64) with .NET 11.0.1 the runtime's diagnostics did not answer
afterwards in 4 of 5 runs, and the debugger was lost at the continue in 3 of 4 with a target that allocates and starts threads. On
.NET 10.0.16 neither happened.

The request was taken for the cause. Nothing had separated it from what `StackInspector` did next: it gave up by closing its connection.

## What separated them

Martin asked whether sampling at a stop has any meaning, and whether the design is sound. Probe
[143](../143-giving-up-on-a-held-runtime.cs) holds the integration suite's snapshot target at a breakpoint, asks its runtime for the
snapshot's session and 0.3 s later for its stop, and then closes the connection or does not. Debug sessions lost, .NET 11.0.1:

| At the stop | omega, macOS arm64 | zbook, Linux x64 | omega-ubuntu, Linux arm64 | omega-windows, Windows arm64 |
|---|---|---|---|---|
| nothing asked | 0 of 8 | 0 of 40 | 0 of 8 | 0 of 8 |
| asked, not cut, held 12.5 s | 0 of 8 | 0 of 40 | 0 of 32 | 0 of 32 |
| `drhook_snapshot` as it is now | 0 of 8 | 0 of 40 | 0 of 24 | 0 of 32 |
| cut after 1 s | 0 of 8 | 0 of 40 | 0 of 24 | 0 of 8 |
| cut after 3 s | 0 of 8 | 0 of 40 | 0 of 24 | 0 of 8 |
| cut after 6 s | 4 of 8 | 1 of 40 | 0 of 24 | 0 of 32 |
| cut after 9 s | 4 of 8 | 4 of 40 | 1 of 24 | 0 of 32 |
| cut after 12 s | 7 of 8 | 1 of 40 | 0 of 24 | 0 of 32 |

Every loss was `DebuggerLost` at the continue. On .NET 10.0.16 the runtime does not open the session while it is held, and nothing was lost
in 3 runs of each case on each machine. Records: [`143-snapshot-of-a-held-runtime/`](143-snapshot-of-a-held-runtime/).

- **Every hold here ended 0.5 s after the cut,** so this table cannot tell the length of the hold from the time of the cut. The next section does.
- **A long hold and a closed connection together do the harm.** Neither alone did any. Requests held for 40 s and not cut did none either, in 3
  of 3 runs on omega.
- **omega carries the evidence for the fix.** A cut from 6 s up lost 15 of 24 there, so 0 of 16 without one is no chance. On zbook it lost 6 of
  120, and 0 of 80 would come by chance about 1.6 times in 100. On omega-ubuntu it lost 1 of 72: too few to tell.
- **On Windows no loss was seen,** in 96 long cuts. A rate of up to 3 in 100 would fit that too.

## A lifetime that runs out during the hold

Martin's next question was whether something had been collected that should not have been, and whether DrHook manages a lifetime badly. The
second part of the probe, [`143-a-thread-that-ends-while-held.cs`](../143-a-thread-that-ends-while-held.cs), on omega, .NET 11.0.1, 24 runs of each:

| Case | Lost |
|---|---|
| asked at once, cut at 12 s, held 12.5 s | 15 |
| asked at once, cut at 1 s, held 12.5 s | 9 |
| asked at 11 s, cut at 12 s, held 12.5 s | 18 |
| asked at once by another process, which is killed at 12 s, held 12.5 s | 12 |
| three full collections forced in DrHook's process, cut at 1 s, held 2 s | 0 |
| the same collections, not cut, held 12.5 s | 0 |
| cut at 1 s, held 3 s | 0 |

- **No collection in DrHook's process is needed:** there was none during any hold that lost a session. Forced ones did no harm.
- **No object of DrHook's is needed either:** a request made by another process costs the session as well.
- **The length of the hold counts, not the time of the cut.**

What runs out is a thread of the target's runtime. Its tiering worker, which compiles hot methods again, ends itself after 4 s with nothing to
do (`TC_BackgroundWorkerTimeoutMs`), also while a debugger holds the target. With only that thread's life changed:

| The tiering worker | cut at 1 s, held 12.5 s | cut at 1 s, held 3 s |
|---|---|---|
| as it is, ends after 4 s | 9 of 24, and 15 of 24 in a run before | 0 of 24, twice |
| does not exist (`DOTNET_TieredCompilation=0`) | 0 of 24, twice | |
| stays for 60 s | 0 of 24, twice | |
| ends after 1 s | | 20 of 24, and 18 of 24 in a run before |

Records: [`omega-thread-lifetime.txt`](143-snapshot-of-a-held-runtime/omega-thread-lifetime.txt), and the runs before in
[`omega-thread-lifetime-first.txt`](143-snapshot-of-a-held-runtime/omega-thread-lifetime-first.txt).

**So a session is lost when the tiering worker has ended during the hold and a trace connection has been cut.** mscordbi's error is always
`CORDBG_E_TARGET_INCONSISTENT` (0x80131C36), at the continue, and the target is alive.

Known from the first measurement: two of the target's threads were found in a patch of the runtime's own debugger, in
`Thread::WaitForDebugSuspendHelper`, 10 s after the continue: the diagnostics server's, in `ep_start_session` → `provider_invoke_callback`, and
the one that writes the trace, in `stop_session` → `provider_invoke_callback` ([stacks](143-snapshot-of-a-held-runtime/omega-net11-threads.txt)).

A reading, not measured: mscordbi raises this error when an event names a thread it does not know, or tells of the end of one that it does not see as
dead (`CordbProcess`, `TargetConsistencyCheck`, v11.0.1). Which check it is, why an open connection keeps the thread's end harmless, and why Linux and
Windows lose so much less, are not known.

## What changed

- **`StackInspector` never cuts a request.** It still answers after 10 s, and deletes its file then. The connection stays open until the
  runtime answers or ends, and the next snapshot of that process waits for it. That also protects a session of another debugger, which DrHook
  cannot see from outside.
- **`drhook_snapshot` refuses this session's own target at a stop** (`heldAtAStop`), as before, for another reason: every managed thread
  stands still, so there is nothing to sample.
- **The monitor (ADR-019) needed no change.** It opens before the runtime runs managed code, or before the attach, and closes after the detach. On
  omega, 5 sessions of 60 stops each, one of them 12 s long, on .NET 10 and on 11: the target's diagnostics answered after every detach.
- `ASnapshotOfATargetHeldAtAStop_SaysThatItsRuntimeDoesNotAnswer_AndOneAfterTheContinueIsTaken` now goes on to its end on .NET 11 too.

The rule: **ask a running program through its diagnostics, a halted one through the debugger, and never cut a connection to a halted one.**

## Not closed

- When drhook-mcp itself ends while such a request is open, the system closes the connection. The process must be another debugger's then.
- A breakpoint that stops the target while a snapshot of it is taken, for 3 s: the snapshot was completed and the session went on, 8 of 8 on both
  runtimes on omega. A longer stop is the same case as above, and the integration suite's
  `ATargetThatIsHaltedDuringTheCapture_EndsTheSnapshotToo` covers it.

## Beside it

The probe's first run on omega-ubuntu hung at its 22nd launch: the target gave no first stop, before anything was asked of it, and DrHook's cleanup
waited in `ICorDebugController::Stop`. That is [finding 125](125-teardown-order-loop.md)'s hang, by its place and by the target's idle threads, seen on .NET 11.0.1
for the first time. ([The debugger's stacks](143-snapshot-of-a-held-runtime/omega-ubuntu-hung-launch-probe-stacks.txt).) The probe now ends at such a launch.
