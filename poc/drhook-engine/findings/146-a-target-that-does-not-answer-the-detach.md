# Finding 146 — a session whose target does not answer waited for ever in its own end

**Status:** fixed 2026-12-23. Seen on omega (macOS 27.0.1 arm64) with .NET 10.0.16 and 11.0.1, and in finding 125's hung launches on omega-ubuntu.

## Why it was looked at

Probe 143 met a launch on omega-ubuntu that never gave its first stop, and `DebugSession.Dispose` then waited for ever in
`ICorDebugController::Stop`. The hung launch is the runtime's own, about one in 1,200 there ([finding 125](125-teardown-order-loop.md)), and Martin decided on
2026-12-14 not to pursue it. The wait without a bound is DrHook's.

## Brought about at will

A process that the operating system has frozen (`SIGSTOP`, `NtSuspendProcess`) answers its debugger as little as one whose launch lost a message.
`Dispose` with a frozen target had not returned after 45 s in 4 of 4 runs, on both runtimes, and returned when the target was let go.

| The target when it was frozen | What waits |
|---|---|
| running | `ICorDebugController::Stop`: the target does not suspend its threads |
| at a stop | `ICorDebugProcess::Detach`: the Stop returns at once, and the detach's own request is not answered |

The second was found only because the test runs through the real worker: a first fix bounded the Stop alone, and `drhook_stop` still ran into
drhook-mcp's 30 s ([the worker's stacks](146-a-target-that-does-not-answer-the-detach/)).

## What it meant

- **Through drhook-mcp:** the worker was discarded after 30 s of debugger work (ADR-016 6.8), an owned target was ended, and the next session was
  fresh. The reply said "suspected", with the cause "unknown".
- **For a host that uses the engine itself,** such as the probes and most of the integration suite: a hang without end.

## What changed

- The whole detach has 15 s (`DebugSession.DetachAnswerBound`), on a thread of its own. After that the debugger is lost, as for the two other causes: no
  further native call, an owned target ended through the operating system, a borrowed one left as it is, and a `DetachNotAnswered` anomaly.
  On Windows a borrowed target ends all the same: the system ends a process with the debugger that is attached to it, and drhook-mcp discards that
  worker ([finding 106](106-worker-process.md)). The reply says which.
- 15 s, so that the end comes before drhook-mcp's 30 s also after the 5 s wait for a launch that never got under way.
- `drhook_stop` and `drhook_detach` answer `status: debuggerLost`, `cause: DetachNotAnswered`, and say what became of the target.
- Tests: `FrozenTargetTest`, through drhook-mcp's supervisor and a real worker, for a launched and an attached target.

## On the real fault

The suite on omega-ubuntu met a launch that never started, on .NET 11.0.1: a test failed after 30.06 s where it would have hung. It did not show the reply, so the
fault was looked for: drhook-worker's own session launched the snapshot target to a breakpoint and stopped it, in three processes at once.
**3 of 3,878 launches did not start** (launches 422, 846 and 2,610 of their processes), finding 125's rate. Each reply came after 30.0 to 30.1 s: 10 s for
the first stop, 5 s for the launch and 15 s for the detach. Each target was ended, and `DetachNotAnswered` raised
([record](146-a-target-that-does-not-answer-the-detach/omega-ubuntu-net11-launches.txt)).

The replies told the reader to check whether the program was a script. For such a launch the reply now says that none of the program's code had
run, and to launch it again.

**Through drhook-mcp none was met in 7,604 launches** in three processes at once, the same day on the same machine
([record](146-a-target-that-does-not-answer-the-detach/omega-ubuntu-net11-launches-mcp.txt)). At the rate above, none would come by chance about 3 times in 1,000.
drhook-mcp starts a fresh worker for each session, so each of these launches was its debugger's first; that this is the reason is a reading. The new reply has
therefore not been seen through drhook-mcp on the real fault, only in the engine's own session.

## Launched once more

The same day `DebugSession.Launch` was given a second try: a launch whose attach times out, or whose first message does not come within 10 s, is ended and made again, once. None of the
program's code has run in it. `LaunchRepeatedTest` freezes the target while dbgshim holds its runtime, which makes the attach time out on macOS and Linux
(`CORDBG_E_TIMEOUT` after 10 s).

**On the real fault:** three processes on omega-ubuntu, .NET 11.0.1, each debugging one session after another for 30 minutes. 9,716 launches, 6 of them not answered (1 in about 1,600), and all 6 at
their breakpoint after 10.4 s, by the second launch in the same process. None failed. The longest of the others took 0.4 s, so 10 s is far from a healthy launch
([record](146-a-target-that-does-not-answer-the-detach/omega-ubuntu-net11-launched-again.txt)).

On Windows the same test crashed the debugger's process at first. mscordbi keeps the callback object of a lost session and calls it when the target ends, and the callback read a process handle
that `Dispose` had closed. What a kept session uses is now kept with it.

## Not closed

- A target that stalls for longer than 15 s but would have answered is lost too. Finding 129's stall took up to 37 s on .NET 10 and would have been
  discarded at 30 s before.
- After such a loss the process cannot debug again safely: the request still waits inside mscordbi. drhook-mcp starts a fresh worker. A host that uses
  the engine itself has to start a process of its own.

## Beside it

On macOS a .NET 10.0.16 program with one frozen child process never sees another child's end, and spins; .NET 11.0.1 does not. Measured with two `/usr/bin`
programs and no debugger. The first form of the test met it, being the parent of its own frozen target.
