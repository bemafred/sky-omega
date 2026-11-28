# Finding 120 — a target frozen from outside the debugger holds DrHook's call: on Windows mscordbi gives up at 360 s with DebuggerError, over the transport it waits for the thaw

**Date:** runs and record 2026-11-28
**Status:** **RECORDED** on omega (macOS 27.0.1 arm64, SIP enabled, .NET 10.0.9), omega-windows (Windows 11 26200
arm64, .NET 10.0.15) and omega-ubuntu (Ubuntu 26.04.1 arm64, Microsoft's .NET 10.0.14 in `~/.dotnet`): one run of probe
120 at `4e631fb` on each, every mode and read path, 24 sessions each on omega and omega-ubuntu and 12 on omega-windows,
RESULT(0) on all three. Trials before it at `80a3405` (below). On 2026-11-28 also on the six GitHub runners at
`64f58e7` (CI run 46164474760), the same modes and sessions, every job exiting 0
([On the runners](#on-the-runners-2026-11-28)): Linux x64, macOS x64 and Windows x64 too, and macOS with direct reads.

## Why

Three things in ADR-016 wait on a debugger failure that can be made on demand (6.7, 6.8):

- the lost path through a worker, which needed probe 106's induced loss: probe 100's crashing target, which hangs the
  debugger in 1 to 7 of 10 runs on Unix and never on Windows;
- drhook-mcp's 30 s bound on debugger work, which no construction held a native call for;
- a real `DebuggerError`, which no run had made on purpose; probe 112 saw one, once, by accident.

And `WorkerTest`'s stand-in for a hung worker stops the worker itself with SIGSTOP, which Windows does not have. A target
frozen by the operating system is a candidate for all of them: everything mscordbi asks of the target's runtime then
goes unanswered.

## What mscordbi does with a request the target does not answer (read)

In dotnet/runtime `release/10.0` (`bc2f6ac`):

- A request that needs the target's runtime is an IPC event. `CordbRCEventThread::SendIPCEvent` (`process.cpp` 9919)
  waits for the target's acknowledgement, for the target's exit, or for `CORDB_WAIT_TIMEOUT`: 360,000 ms in a release
  build (`process.cpp` 260; `DbgWaitTimeout` changes it only in a debug build).
- On the timeout it reads the target's control block (`CheckForUnrecoverableError`) and, finding no error there, calls
  `UnrecoverableError` with `CORDBG_E_TIMEOUT` (`0x80131C08`). That writes the error into the target's control block and
  only then sends `DebuggerError` (`process.cpp` 8491).
- Windows reads and writes a suspended process's memory without its help. On Linux and macOS mscordbi reads it directly
  when it can (`ShimRemoteDataTarget::ReadVirtual`), else over the transport, and always writes over the transport
  (`ShimRemoteDataTarget::WriteVirtual`). A transport request waits for its reply or for the target's exit, with no
  timeout (`DbgTransportSession::SendRequestMessageAndWait`, `INFINITE`).
- `CordbProcess::StopInternal` sets its own timeout to `INFINITE`, so a pause of a frozen target is not bounded either.

## What was run

[Probe 120](../120-freeze-smoke.cs) with [its target](../120-freeze-target.cs), one session per debugger process, as
drhook-mcp gives each session a worker of its own. The child starts the target and attaches, pauses it, sets a
breakpoint on `Probe120.Beat` at that stop, and runs to it. It then freezes the target (SIGSTOP; on Windows
`NtSuspendProcess`, an ntdll export Microsoft does not document) and, on a thread of its own, sets a second breakpoint,
on `Probe120.Mark`. That is what `drhook_break_function` does at a stop, and it is debugger work under drhook-mcp's 30 s
bound. After the hold it thaws the target and waits up to 30 s for the call.

- **thaw:** hold 40 s, past the 30 s bound and one 5 s health period. 10 sessions per read path.
- **frozen:** hold 420 s, past mscordbi's 360 s. 2 sessions per read path.

Read paths as probes 102 and 112: on Linux a descendant read directly and a reparented target over the transport; on
macOS a dotnet-hosted target and an apphost one, both over the transport on omega; Windows has no transport.

## Results

| Machine, read path | thaw: held 40 s, released by the thaw, breakpoint set, natural exit | frozen: what ended the call |
|---|---|---|
| omega-windows, direct | 10 of 10, released 1–2 ms after the thaw | 2 of 2: `DebuggerError` `0x80131C08` at 360,015 and 360,016 ms, the target still frozen; the call returned 2 ms later, the breakpoint not set |
| omega-ubuntu, descendant (direct) | 10 of 10, released 0–1 ms after the thaw | 2 of 2: nothing while frozen; `DebuggerError` `0x80131C08` 13 ms after the thaw (420,094 and 420,115 ms), the call returned 14 ms after it, the breakpoint not set |
| omega-ubuntu, reparented (transport) | 10 of 10, released 4–5 ms after the thaw | 2 of 2: nothing; held the whole 420 s, released 5 ms after the thaw with the breakpoint set, natural exit |
| omega, dotnet (transport) | 10 of 10, released 3 ms after the thaw | 2 of 2: nothing; held the whole 420 s, released 3 ms after the thaw with the breakpoint set, natural exit |
| omega, apphost (transport) | 10 of 10, released 1–3 ms after the thaw | 2 of 2: as the dotnet path, released 2–3 ms after the thaw |

- **After a `DebuggerError`** the session was lost, and its Dispose made no native call. The target had not ended 10 s
  after its stop file was written, so it was held: it was at a stop when it was frozen, and nothing continued it. On Windows it ended with the debugger's process (gone 2 s after the child ended, 2 of 2), as
  6.5 reads for a lost debugger. On Linux it was still alive, held, 2 s after the child ended, and the parent ended it
  (2 of 2): a lost debugger leaves a stopped Unix target frozen, as 6.5 also reads.
- **No other anomaly** in any of the 60 sessions; the only anomalies are those four `DebuggerError`s.

Records: [omega](120-freeze/omega.json), [omega-windows](120-freeze/omega-windows.json),
[omega-ubuntu](120-freeze/omega-ubuntu.json).

## On the runners (2026-11-28)

Probe 120 at `64f58e7` on GitHub's six runners (CI run 46164474760), 24 sessions each on the macOS and Linux runners
and 12 on the Windows ones. The macOS runners read a `dotnet`-hosted target directly, since `task_for_pid` succeeds
there (finding 101), and an apphost target over the transport; on Linux the descendant reads directly and the
reparented target over the transport.

| Runner, read path | thaw: released, breakpoint set, natural exit | frozen 420 s: what ended the call |
|---|---|---|
| Windows x64, direct | 10 of 10, 0–1 ms after the thaw | 2 of 2: `DebuggerError` `0x80131C08` at 360,011 and 360,013 ms, the target still frozen |
| Windows arm64, direct | 10 of 10, 0–1 ms | 2 of 2: `DebuggerError` at 360,004 and 360,009 ms, the target still frozen |
| Linux x64, descendant (direct) | 10 of 10, 0–1 ms | 2 of 2: `DebuggerError` 7 ms after the thaw |
| Linux arm64, descendant (direct) | 10 of 10, 0–1 ms | 2 of 2: `DebuggerError` 9 and 10 ms after the thaw |
| macOS x64, `dotnet` (direct) | 10 of 10, 0–1 ms | 2 of 2: `DebuggerError` 12 and 22 ms after the thaw |
| macOS arm64, `dotnet` (direct) | 10 of 10, 0–3 ms | 2 of 2: `DebuggerError` 7 and 28 ms after the thaw |
| Linux x64, reparented (transport) | 10 of 10, 1–3 ms | 2 of 2: nothing; released 2 ms after the thaw, breakpoint set, natural exit |
| Linux arm64, reparented (transport) | 10 of 10, 2–3 ms | 2 of 2: as Linux x64 |
| macOS x64, apphost (transport) | 10 of 10, 6–7 ms | 2 of 2: as Linux x64, released 7 ms after the thaw |
| macOS arm64, apphost (transport) | 10 of 10, 5–11 ms | 2 of 2: as Linux x64, released 3 and 9 ms after the thaw |

- **The three ways hold on all six runners:** a thaw releases the held call usable (100 of 100 thaw sessions, and the 8
  frozen transport sessions); mscordbi ends it at 360 s on Windows while the target stays frozen; with direct reads on
  Linux and macOS the `DebuggerError` comes only at the thaw; over the transport nothing ends it.
- **macOS with direct reads behaves as Linux with direct reads.** omega reads every target over the transport, so this
  is the first macOS run of that path.
- **After a `DebuggerError`** the target was held, alive 2 s after its debugger's process ended, and the parent ended
  it on every macOS and Linux runner (8 of 8); on Windows it ended with the debugger's process (4 of 4).
- **The only anomalies** are those 12 `DebuggerError`s.

Records: [Linux x64](120-freeze/runner-linux-x64.json), [Linux arm64](120-freeze/runner-linux-arm64.json),
[macOS x64](120-freeze/runner-macos-x64.json), [macOS arm64](120-freeze/runner-macos-arm64.json),
[Windows x64](120-freeze/runner-windows-x64.json), [Windows arm64](120-freeze/runner-windows-arm64.json).

## The trials before the record (`80a3405`)

- **The first breakpoint was set on a running target.** DrHook does not do that: `drhook_attach` pauses a target that
  does not stop by itself and sets breakpoints at that stop. Set on the running target it was not set in 4 of 10
  sessions on omega-windows and 8 of 20 on omega-ubuntu. Every session that reached the freeze went as predicted (thaw
  mode: 6 on omega-windows, 12 on omega-ubuntu, 2 on omega). The probe now pauses first (`4e631fb`).
- **The first frozen prediction for Unix was refuted on omega.** It was a `DebuggerError` right after the thaw on every
  Unix path. Over the transport the call was held the whole 420 s, released 2–4 ms after the thaw with the breakpoint
  set, and no `DebuggerError` came (2 of 2). Read as: the call waits in a transport request, which has no timeout,
  before it reaches the IPC wait that has one; where exactly it waits is not recorded. The prediction for a transport
  path became the thaw mode's, in the probe's header, before the record.
- **Not a record:** the second of those two sessions started in the same second as a rebuild of the probe, so which code
  it ran is not certain.

## What this establishes

- **Freezing the target holds a DrHook call that needs the target, on every machine and read path run.** Only on
  Windows does anything end it while the target stays frozen. A thaw before that releases it within 5 ms, with the
  session usable: the breakpoint set and the target's natural exit, in 50 of 50 thaw sessions, and in 6 of 6 frozen
  sessions over the transport, after 420 s.
- **On Windows it makes a real `DebuggerError` on demand**, `CORDBG_E_TIMEOUT` 15 to 16 ms after mscordbi's 360 s,
  while the target is still frozen.
- **On Linux with direct reads it makes one only at the thaw**, since mscordbi writes its error into the target over the
  transport and that write waits for the target.
- **Over the transport it makes none**: the call waits as long as the target is frozen, and the thaw releases it as if
  nothing had happened.

## What it means for DrHook

- **The 30 s debugger-work bound** (6.8) has a construction on every platform: a frozen target at a stop and a
  breakpoint request. By its code (`Supervisor.Supervise`) the supervisor suspects the worker at its first health request
  after 30 s of debugger work. Not run through drhook-mcp yet.
- **Windows is covered.** `NtSuspendProcess` freezes the target as SIGSTOP does, so the construction is not POSIX-only,
  unlike `WorkerTest`'s SIGSTOP of the worker.
- **A real `DebuggerError`** (6.8): on Windows, 6 minutes of freeze; on Linux with direct reads, the same and then a
  thaw. drhook-mcp's worker would be suspected at 30 s and discarded long before, so the `DebuggerError` path through a
  worker can only be reached by a test that drives the engine itself, as this probe does, or by a longer bound.
- **The lost path through a worker** (6.7): a worker discarded on suspicion with its target frozen at a stop. What the
  target does then (frozen, then thawed by the test) is the Target preservation question of 6.5.

## Not established

- ~~**The runners**~~ (2026-11-28, above).
- **Where a transport-path call waits.** Read from the source as a transport request; no stack was recorded.
- **A target frozen while running** rather than at a stop; and requests other than setting a breakpoint.
- **Through drhook-mcp and its worker.** The probe drives `DebugSession` in its own process.

## Next (proposed, not decided)

1. ~~Run probe 120 on the six runners.~~ Run 2026-11-28 (above).
2. A `WorkerTest` case: a frozen target at a stop and `drhook_break_function`, the worker suspected and discarded
   past 30 s, then a fresh session; on every platform, Windows included.
