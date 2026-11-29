# Finding 106 — the debugger in a worker process (ADR-016 Step 5): the supervisor recovered from every lost debugger; a target held at a stop when its worker dies stays held on Unix and dies on Windows

**Date:** runs and record 2026-11-17
**Status:** **RECORDED** on zbook (Linux x64), macbook (macOS arm64), omega-windows (Windows 11 arm64) and
omega-ubuntu (Linux arm64). Probe 106 ran at `81859423`, 20 runs per mode on each machine. Every machine gave
RESULT(0): each mode's prediction held. On 2026-11-28 its two running modes (below), 10 runs each, on omega (macOS
arm64) and omega-ubuntu at `b02d55a` and on omega-windows at `12574de`, RESULT(0) on all three. Also on 2026-11-28,
every mode on the six GitHub runners at `64f58e7`, 10 runs each (CI run 46164438575): RESULT(0) on both Windows
runners, RESULT(1) on the four others from the probe's classifier, which predated the engine's own verdict
([On the runners](#on-the-runners-2026-11-28)); the fixed classifier on omega, RESULT(0). On 2026-11-29, every mode
with the fixed classifier on the six runners at `61ba4b2`, 10 runs each (CI run 46300130654): RESULT(0) on all six
([The fixed classifier on the runners](#the-fixed-classifier-on-the-runners-2026-11-29)).

The machines are those Martin approved for Step 5 on 2026-11-17 (ADR-016 Step 0), plus zbook, where Step 4's probes
also ran, and the runners. Not run yet: Ubuntu's own .NET build on omega-ubuntu (finding 102 ran both builds there).

## What was run

[`106-supervisor.cs`](../106-supervisor.cs) never loads DrHook.Engine. It drives [`106-worker.cs`](../106-worker.cs),
which hosts the engine for one session per process, over NDJSON on stdin and stdout. Before the supervisor discards a
worker, it writes its intent and the target's last known state to a journal, then ends the worker through the
operating system. The probe's header has each mode's hypothesis and construction. In short:

| Mode | Construction |
|------|--------------|
| induce-and-recover | Each attempt is a worker that launches probe 100's crash target (`flood-segv`: it floods thread events and faults in native code 0.5 to 3 s after the attach) and continues every stop. There are up to 8 attempts. The first one in which the worker reports its debugger lost is discarded, and a fresh worker runs a session: launch, a Break stop, locals, a natural end with `ProcessExited`. |
| supervisor-detects | The same, except that the supervisor ignores the worker's verdict. After each crash it asks the same worker to attach to a fresh target, with a 30 s bound. No answer within the bound means the worker is suspected, discarded, and replaced by a fresh session. The decision is then compared with the worker's own facts. |
| held-launched, held-attached | A worker launches the target ([`106-worker-target.cs`](../106-worker-target.cs)), or attaches to one the supervisor started. It reads locals at a Break stop, and is then discarded while healthy. The supervisor watches the target's beat file for 10 s, attaches a fresh worker if the target is alive, and gives it 60 s to finish. |

| Machine | OS, architecture | .NET |
|---------|------------------|------|
| zbook | Ubuntu 26.04.1, x64, metal, 8 cores | 10.0.14, Microsoft's |
| macbook | macOS 26.4.1, arm64 (M1 Pro), 8 cores, SIP enabled | 10.0.15, Microsoft |
| omega-windows | Windows 11 (26200), arm64, Parallels VM on omega | 10.0.15, Microsoft |
| omega-ubuntu | Ubuntu 26.04.1, arm64, Parallels VM on omega, 4 cores | 10.0.14, Microsoft's (`~/.dotnet`) |

- macbook and zbook ran at the same time, and omega-windows ran alongside both.
- omega-ubuntu ran later, 11:06 to 12:23 UTC. For most of that time, omega-windows was running probe 112.
- omega itself was building and testing Mercury at times (sky-omega).

Nothing in the probe measures speed beyond its bounds. The logs, and the journals of zbook and omega-ubuntu, are in
[`106-worker-process/`](106-worker-process/).

## Results

| Mode | zbook | macbook | omega-ubuntu | omega-windows |
|------|-------|---------|--------------|---------------|
| induce-and-recover | lost and recovered, 20 of 20 | lost and recovered, 20 of 20 | lost and recovered, 11 of 20; never lost in 9 | never lost, 20 of 20; fresh session ok |
| supervisor-detects | suspected and recovered, 20 of 20 | suspected and recovered, 16 of 20; never lost in 4 | suspected and recovered, 17 of 20; never lost in 3 | never lost, 20 of 20; fresh session ok |
| held-launched | **held**, reattach failed, 20 of 20 | **held**, reattach failed, 20 of 20 | **held**, reattach failed, 20 of 20 | **died**, 20 of 20 |
| held-attached | **held**, reattach failed, 20 of 20 | **held**, reattach failed, 20 of 20 | **held**, reattach failed, 20 of 20 | **died**, 20 of 20 |

A run that was never lost made all 8 attempts, and its fresh session succeeded too.

## Recovery from a lost debugger

**On Linux and macOS, a crash during a request lost the worker's debugger often.** A run stops at its first loss,
so each count below includes the attempt that was lost:

| Machine | Lost, induce-and-recover | Lost, supervisor-detects |
|---------|--------------------------|--------------------------|
| zbook | 20 of 44 attempts | 20 of 54 |
| macbook | 20 of 64 attempts | 16 of 91 |
| omega-ubuntu | 11 of 97 attempts | 17 of 83 |
| omega-windows | 0 of 160 attempts | 0 of 160 |

That fits findings 104 and 105: Windows has no PAL, and never hung. omega-ubuntu lost its debugger less often than
zbook and macbook did, 11 to 20 % of attempts against 18 to 45 %. The probe does not show why.

**The worker's own detection is fast and has a wide margin.** The worker calls its debugger lost when the target is
gone and no `ProcessExited` comes within 2 s.

- It reported the loss 2.0 s after it saw the target gone, every time (2,002 to 2,031 ms).
- When the debugger was not lost, `ProcessExited` came 0 to 26 ms after the target was gone on zbook, 0 to 35 ms on
  macbook, 0 to 25 ms on omega-ubuntu, and 0 to 138 ms on omega-windows.

So finding 105's detector held in every attempt on all four machines.

**Recovery took milliseconds to discard, and seconds to a working session.**

| Machine | Ending the worker (OS kill) | Fresh session complete, after the discard |
|---------|-----------------------------|-------------------------------------------|
| zbook | 3 to 7 ms | 2.4 to 2.5 s |
| macbook | 13 to 15 ms | 3.2 to 3.7 s |
| omega-ubuntu | 1 to 6 ms | 2.3 to 2.4 s |

The fresh session (a new worker, a launch, a Break stop, locals, and a natural end with `ProcessExited`) succeeded in
all 104 recoveries. With no loss before them, 40 of 40 fresh sessions succeeded on Windows, and 12 of 12 on
omega-ubuntu.

**The supervisor detected a lost debugger from outside, without the worker's verdict.**

- Every suspicion agreed with the worker's own facts (no `ProcessExited`): 20 of 20 on zbook, 16 of 16 on macbook,
  and 17 of 17 on omega-ubuntu.
- No worker was suspected that had not lost its debugger.
- Detecting it from outside costs the bound, 30 s here, against the worker's 2 s. The fresh session then completed
  1.4 s (zbook and omega-ubuntu) and 2.2 to 2.7 s (macbook) after the discard.

## A target held at a stop when its worker dies

Step 5's open question, recorded per platform. Launched and attached targets behaved the same.

**Linux and macOS: the target stays held, and no debugger can take it over.** This held in 120 of 120 runs, 40 on
each machine, on x64 and arm64:

- The target was alive, and its beat did not move for 10 s.
- A fresh worker's attach failed after about 10 s with `CORDBG_E_TIMEOUT` (`0x80131C08`) (on omega-ubuntu,
  10,018 to 10,051 ms).
- The target was still held 60 s later, so the probe ended it, and recorded that in the journal.

This is what the omega smoke at `a7583ee4` showed on 2026-11-07. Such a target can be ended only by the operating
system.

**Windows: the target dies with its worker.** This held in 40 of 40 runs:

- The target was gone 0 ms after the discard.
- Its beat stayed at the round it was held at, so it never ran on. The probe's line "the target ended by itself"
  says only that it was gone.

Windows documents that a process debugged through the Win32 debugging API is ended when its debugger exits, unless
the debugger has called `DebugSetProcessKillOnExit(FALSE)`. mscordbi debugs through that API on Windows. Whether it
makes that call was not read.

So on these platforms, no worker loss preserves a target that is held at a stop. On Unix the target is left
suspended and cannot be debugged again; on Windows it is killed. That bears on ADR-016's Target preservation gate.

## A target running when its worker dies (2026-11-28)

The running modes: as the held modes, but the target breaks only once; the worker continues it from that stop, the
supervisor sees its beat advance under the debugger, and then discards the healthy worker. The target is watched for
10 s: died, ran on (its beat still advancing in the last 2 s of the watch), or held. Launched and attached targets
behaved the same.

**Linux and macOS: the target runs on for about 7 s, then is held, and no debugger can take it over.** This held in
40 of 40 runs, 20 on each machine:

| Machine | The beat last advanced, after the discard | The round it stopped at | Reattach |
|---|---|---|---|
| omega (macOS 27.0.1 arm64, .NET 10.0.9) | 6,394 to 7,742 ms | 134 to 136 | failed, `CORDBG_E_TIMEOUT`, 20 of 20 |
| omega-ubuntu (Ubuntu 26.04.1 arm64, Microsoft's .NET 10.0.14) | 6,578 to 7,906 ms | 139 to 141 (18); twice the beat file was empty | failed, `CORDBG_E_TIMEOUT`, 20 of 20 |

- The target was seen running when the worker was discarded: at round 2 when launched, at round 20 to 22 when
  attached (started a second earlier). It stopped near the same round either way, so the hold came about 8 s after the target
  started, not at a fixed time after the discard.
- An empty beat file means the target was held between the truncation and the write of `File.WriteAllText`.
- Every target was still held 60 s later, and the probe ended it.
- Not recorded: what held it. Read as: the target's runtime raised a debug event, and with no debugger to continue it,
  it waited.

**Windows: the target dies with its worker, as predicted.** 20 of 20 runs at `12574de`: gone 0 to 2 ms after the
discard. That is what the held modes showed (40 of 40), read as kill on exit (finding 118) and the runtime's own end
when its debugger's process handle is signalled (finding 119).

At `b02d55a` 3 of 20 Windows runs failed their setup: the continued target's beat did not advance within 5 s. Every
one of the other 17 died 0 to 2 ms after the discard. On Windows `File.ReadAllText` shares a file for reading only, so
a write by the target that meets the supervisor's read fails with a sharing violation, an exception the debugger stops
at with nobody to continue it. That fits; it was not shown. At `12574de` the supervisor reads sharing read, write and
delete, and no run failed its setup. Linux and macOS do not lock a file a reader has open, so the Unix runs at `b02d55a`
stand.

So a worker's loss preserves no target, whether it is at a stop or running: on Unix a running target is held within
seconds, at its next debug event as read, and on Windows it is killed.

Records: [omega](106-worker-process/running-omega.txt), [omega-ubuntu](106-worker-process/running-omega-ubuntu.txt),
[omega-windows](106-worker-process/running-omega-windows.txt), and the earlier Windows run
[at `b02d55a`](106-worker-process/running-omega-windows-b02d55a.txt).

## On the runners (2026-11-28)

Probe 106 at `64f58e7`, every mode, 10 runs each, on GitHub's six runners (CI run 46164438575, `drhook-probe.yml`),
.NET 10.0.15 in the supervisor:

| | Linux x64 | Linux arm64 | macOS x64 | macOS arm64 | Windows x64 | Windows arm64 |
|---|---|---|---|---|---|---|
| induce-and-recover: debugger lost | 6 of 80 attempts | 26 of 80 | 22 of 80 | 22 of 80 | 0 of 80 | 0 of 80 |
| supervisor-detects: worker suspected | 6 of 10 runs | 10 of 10 | 10 of 10 | 7 of 10 | 0 of 10 | 0 of 10 |
| held at a stop when its worker died | held, 20 of 20 | held, 20 | held, 20 | held, 20 | died, 20 | died, 20 |
| running when its worker died | held, 20 of 20 | held, 20 | ran on, 20 | ran on 18, held 2 | died, 20 | died, 20 |
| a fresh attach to a surviving target | `CORDBG_E_TIMEOUT`, 40 of 40 | 40 of 40 | 40 of 40 | 40 of 40 | — | — |

The fresh session succeeded in every run of every mode, on every runner: launch, Break stop, locals, natural end.

**RESULT(1) on the four macOS and Linux runners is the probe's, not DrHook's.** Since `2635eb6` (2026-11-21) the engine
calls its debugger lost itself when the target has ended and no `ProcessExited` came within 2 s (ADR-016 6.8), and the
worker then reports `debugger-lost`. The probe still looked only for its own bound's `no-exited` and `debugger-stuck`.
So induce-and-recover took a lost debugger for a usable one ("not induced", 10 of 10 runs on each), and
supervisor-detects recorded no fact for it ("none") and took each suspicion to disagree with the facts.
- In induce-and-recover the worker printed `debugger-lost` in the attempts the table counts; every other attempt's
  `ProcessExited` came, 0 to 25 ms after the target's end in the Linux x64 record; no attempt reported `no-exited`.
- In supervisor-detects every suspicion followed an attempt whose facts the probe recorded as none, and each such
  attempt ended 3.2 to 6.0 s after it began. So its outcome was `debugger-lost`: it was neither `exited` nor
  `no-exited`, and a target still running would have taken the worker's 30 s. Inferred: the probe did not print the
  outcome.
- The classifier now takes `debugger-lost` as the worker's verdict in induce-and-recover, and as a fact that agrees with
  a suspicion in supervisor-detects. On omega, 3 runs of each: lost in 3 of 3, the engine's verdict 2,011 to 2,029 ms
  after the worker saw the target gone; suspected in 3 of 3, each agreeing with `debugger-lost`; RESULT(0)
  ([record](106-worker-process/omega-classifier-fixed.txt)).

**A running target on the macOS runners mostly ran on.** On Linux it was held 6.3 to 7.5 s after the discard, as on
omega and omega-ubuntu. On the macOS runners 38 of 40 targets were still advancing 10 s after the discard, their beat
at 59 to 93 against 143 to 147 on Linux (each round sleeps 50 ms, and the macOS runners' rounds were slower); the 2 that
were held stopped 6.9 and 7.2 s after the discard. A fresh attach failed with `CORDBG_E_TIMEOUT` for every surviving
target on every Unix runner, held or running. So a target whose worker is lost cannot be debugged again even when it
runs on. Not established: what holds a running target, and what makes the macOS runners differ.

**Windows** lost no debugger in 160 attempts per runner, as finding 104 predicts, and every target died with its worker.

Records: [Linux x64](106-worker-process/runner-linux-x64-64f58e7.txt),
[Linux arm64](106-worker-process/runner-linux-arm64-64f58e7.txt),
[macOS x64](106-worker-process/runner-macos-x64-64f58e7.txt),
[macOS arm64](106-worker-process/runner-macos-arm64-64f58e7.txt),
[Windows x64](106-worker-process/runner-windows-x64-64f58e7.txt),
[Windows arm64](106-worker-process/runner-windows-arm64-64f58e7.txt).

## The fixed classifier on the runners (2026-11-29)

Probe 106 at `61ba4b2`, every mode, 10 runs each, on the six runners (CI run 46300130654), .NET 10.0.15 in the
supervisor. Two commits since `64f58e7` bear on it:
- `05972de`: the classifier takes the engine's `debugger-lost` as the worker's verdict.
- `b1f5175`: the engine's 2 s bound for `ProcessExited` leaves out a stall of the thread that waits for it.

RESULT(0) on all six runners: every mode's prediction held. An induce-and-recover run now ends at its first lost
debugger, so it makes fewer than 8 attempts.

| | Linux x64 | Linux arm64 | macOS x64 | macOS arm64 | Windows x64 | Windows arm64 |
|---|---|---|---|---|---|---|
| induce-and-recover: runs that lost the debugger | 9 of 10 (46 attempts) | 10 of 10 (22) | 10 of 10 (37) | 8 of 10 (39) | 0 of 10 (80) | 0 of 10 (80) |
| the lost attempts' verdict: the engine's `debugger-lost`, the worker's `no-exited` | 9, 0 | 10, 0 | 1, 9 | 4, 4 | — | — |
| supervisor-detects: runs suspected, each agreeing with the worker's facts | 9 of 10 | 10 of 10 | 10 of 10 | 10 of 10 | 0 of 10 | 0 of 10 |
| a fresh session after each discard of a lost worker | 18 of 18, 1.3–2.4 s | 20 of 20, 1.4–2.9 s | 20 of 20, 3.3–5.6 s | 18 of 18, 3.7–5.0 s | — | — |
| held at a stop when its worker died | held, 20 of 20 | held, 20 | held, 20 | held, 20 | died, 20 | died, 20 |
| running when its worker died | held, 20 of 20 | held, 20 | ran on, 20 | ran on 16, held 4 | died, 20 | died, 20 |
| a fresh attach to a surviving target | `CORDBG_E_TIMEOUT`, 40 of 40 | 40 of 40 | 40 of 40 | 40 of 40 | — | — |

The fresh session at the end of each run succeeded in every run of every mode, on every runner. Each lost worker was
discarded in 2 to 24 ms.

**On the macOS runners the worker's own bound gave most verdicts.**
- After the worker sees the target gone, it waits 2 s for `ProcessExited`. Then it asks the engine whether the debugger
  is lost. It reports `debugger-lost` if the engine says so, and its own `no-exited` if not.
- Linux runners: the engine had called it lost in all 19 attempts, 2,004 to 2,010 ms after the worker saw the target
  gone.
- macOS runners: the engine had called it lost in 5 of the 18 lost attempts, 2,004 to 2,058 ms after. In the other 13,
  the worker reported `no-exited`, 2,009 to 2,108 ms after.
- At `64f58e7`, every lost attempt the records show was `debugger-lost`, 44 of them on the macOS runners. Those
  were all in induce-and-recover, since supervisor-detects did not print the outcome then.
- Both answers count as the worker's verdict, and the supervisor recovered from each.
- Not established: why the engine's verdict came later on the macOS runners at `61ba4b2`.
  - `b1f5175` can only make it later: it adds a stall of the waiting thread to the 2 s.
  - Whether such stalls happened is not in these records.
- drhook-mcp has no bound of its own, so there the verdict is the engine's alone.

**Two lost debuggers on macOS x64 still answered the next attach** in supervisor-detects, in 227 and 210 ms
("although no ProcessExited came"). The probe did not suspect either, and a later attempt in each run was suspected.
After the first, the same worker's next session delivered `ProcessExited` at the target's death. So a lost
`ProcessExited` did not leave that worker unusable for its next session. drhook-mcp runs one session per worker, so it
does not depend on this.

**One induce attempt on macOS x64 was lost through a `DebuggerError`** ("debugging services for the process are
disabled", `0x80004005`). The engine's `debugger-lost` came before the worker saw the target gone. At `64f58e7` one
attempt there had the same `DebuggerError`, after the worker saw the target gone.

**A running target** was held on the Linux runners:
- attached targets last advanced 6.3 to 6.5 s after the discard;
- launched targets, 7.3 to 7.5 s after.

On the macOS runners, 36 of 40 still ran 10 s after the discard. The 4 that were held (macOS arm64, attached) last
advanced 7.0 to 8.0 s after the discard. Twice on macOS x64 the probe read an empty beat 10 s after the discard. Each
time, the target's last advance was still read, 9,716 and 9,898 ms after the discard. As at `64f58e7`, no surviving
target on a Unix runner could be attached again, held or running.

**Windows** lost no debugger in 160 attempts per runner, and every target died with its worker.

Records: [Linux x64](106-worker-process/runner-linux-x64-61ba4b2.txt),
[Linux arm64](106-worker-process/runner-linux-arm64-61ba4b2.txt),
[macOS x64](106-worker-process/runner-macos-x64-61ba4b2.txt),
[macOS arm64](106-worker-process/runner-macos-arm64-61ba4b2.txt),
[Windows x64](106-worker-process/runner-windows-x64-61ba4b2.txt),
[Windows arm64](106-worker-process/runner-windows-arm64-61ba4b2.txt).

## What the supervisor reported

Before every discard, the journal recorded:

- the intent, the worker and the reason;
- the target's last known state;
- who observed that state, and when;
- how certain it was.

zbook's journal has 200 lines. Each of its 80 discards was journaled before the kill, and confirmed after it
(`discarded`). The 40 held targets the probe ended are recorded as `kill-target`. omega-ubuntu's journal has 176
lines: 68 discards, each journaled before the kill and confirmed after it, and 40 `kill-target`. The target states
the journals recorded:

| Mode | State | Certainty |
|------|-------|-----------|
| induce-and-recover | `crashed: gone` | `observed (waitid on the worker's own child)` |
| held-* | `held at a Break stop`, with its round | `observed` |
| supervisor-detects | `crashed: gone (the worker's report)` | `reported by a worker later suspected` |

Something observed the target in every case, so no entry needed `unknown`.

## What this establishes

- **The design works on the four machines run** (Linux x64 and arm64, macOS arm64, Windows arm64).
  - The supervisor detects a lost debugger, either from the worker's 2 s check or from outside by a bound.
  - It discards the worker in milliseconds, and a fresh worker's session succeeds.
  - It recovered 104 of 104 losses on Linux and macOS. On Windows the debugger was never lost.
- **Losing a worker costs a target held at a stop**, on every platform here, in opposite ways.
- **It costs a running target too** (2026-11-28): held about 8 s after its start on Linux and macOS, 40 of 40; dead
  at once on Windows, 20 of 20.

## Not established

- ~~The runners~~ (run 2026-11-28, above). Ubuntu's own .NET build on omega-ubuntu.
- ~~The fixed classifier on the runners.~~ Run 2026-11-29 at `61ba4b2` (above); RESULT(0) on all six.
- Why the engine called the debugger lost within the worker's 2 s in 5 of 18 lost attempts on the macOS runners at
  `61ba4b2`, against all that the `64f58e7` records show and all on the Linux runners (above).
- Why omega-ubuntu lost its debugger less often than zbook and macbook.
- ~~A target that is running, not stopped, when its worker dies.~~ Run 2026-11-28 (above). Still not established: what
  holds it on Unix, and why about 8 s after it started.
- Why a Unix target whose worker died cannot be attached again, held or running (the runners). The runtime may still
  consider a debugger attached; not read.
- Whether mscordbi on Windows leaves kill-on-exit at its default. *Read 2026-11-24 ([finding 118](118-held-after-detach.md)):
  it does. It asks for `DebugSetProcessKillOnExit(FALSE)`, but its Windows pipeline only stores the value.*
- DrHook's real shape, with `drhook-mcp` as the supervisor. The supervisor here is a probe.

## Next (proposed, not decided)

1. ~~Run on omega-ubuntu once zbook can reach it.~~ Run on 2026-11-17, Microsoft's .NET build; RESULT(0).
2. ~~Add probe 106 to `drhook-probe.yml` for the six runners.~~ Added 2026-11-28 (`3c27876`, every mode, 10 runs
   each) and run (above). The fixed classifier ran there on 2026-11-29 at `61ba4b2`; RESULT(0) on all six.
3. ~~Run a target that is running when its worker dies (a held-mode variant that continues the target before the
   discard).~~ Run 2026-11-28 (above).
4. Take the rest to Step 6: the worker's lifetime and protocol, and what DrHook does with a target at a stop when its
   worker must go. That last choice is the Target preservation gate.
