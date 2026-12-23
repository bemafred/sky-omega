# Finding 142 — a detach refused at a target's end, and a callback freed all the same, crashed the debugger on .NET 11

**Status:** fixed 2026-12-23. Seen on omega (macOS 27.0.1 arm64), targets on .NET 11.0.1. The fault is in 1.11.0 and before.

## What was seen

`EndedTargetTest`'s case of a target killed from outside while it stands at a breakpoint, with the session disposed at once:

| Runtime | Before | After |
|---|---|---|
| .NET 11.0.1 | 5 of 5 crashed | 0 of 5 |
| .NET 10.0.16 | 0 of 5 | 0 of 5 |

The end raised two anomalies, `0x80131C21` from Detach and `0x80131C15` from Terminate. Then the test host died with
`SIGSEGV` in `ExitProcessWorkItem::Do`, in mscordbi. A small driver with the same kill did not crash in 5 runs on .NET 11:
the timing decides.

mscordbi comes from the target's runtime. So this concerns targets on .NET 11, whichever .NET DrHook itself runs on.

## Why

- When a target ends, DrHook waited 200 ms (`ExitWorkSettleMs`) for mscordbi to process the exit, and then detached. Here mscordbi had not
  processed it by then. It still counted the breakpoint as set, and refused: `CORDBG_E_DETACH_FAILED_OUTSTANDING_BREAKPOINTS`. Why it
  takes longer on .NET 11 is not known.
- DrHook then freed its callback object, as after a detach that had succeeded. mscordbi still held it, processed the exit, and
  called it.

## What changed

- **The detach is asked again** while the target has ended and the detach is refused, every 10 ms, for at most
  `ExitDeliveryBound` (2 s). mscordbi keeps its process object on this refusal for that purpose: "Gives client a chance to
  fix detach issue and retry" (`CordbProcess::Detach`, dotnet/runtime release/10.0).
- **After a refused detach nothing is released.** The session is kept for the process's life, as a lost debugger's is. This holds for
  every refusal, a living target's too, which findings 89 and 137 met in other ways.
- `Dispose` and `DetachLeaveRunning` had a copy each of the release. They share one now, `ReleaseTheDebugger`.

With the second change alone the test does not crash either: the refusal is then an anomaly.

## How it was found

By running the suite on .NET 11, when the question came whether to do so as a rule. On .NET 10 the fixed wait has been long
enough in every run so far, and nothing guaranteed it.
