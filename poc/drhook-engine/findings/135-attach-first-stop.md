# Finding 135 — drhook_attach let its target run for 5 s with no breakpoint set, so work done once was missed

**Status:** FIXED 2026-12-21, and its rest on 2026-12-22 (the last section) — observed on omega (macOS 27.0.1 arm64, .NET 10.0.16) before and after, and after the fix on
omega-ubuntu (.NET 10.0.14) and omega-windows (.NET 10.0.16), both arm64.

## The question

`EngineSteppingSession.AttachAsync` waited 5 s for a stop before it asked for a pause, because "most targets break on
attach". In 22 of 22 attaches none did ([finding 132](132-monitor-at-attach.md)). Which targets stop by themselves, and
what does the wait cost?

## The probe

`135-attach-first-stop.cs <mode> <runs> <target dll>` calls the worker's own `AttachAsync` on
`135-attach-first-stop-target.cs` in one of five modes. The hypotheses for both orders, the wait first and the pause at
once, were written in it before the runs.

## Observed on omega

| The target | Before: the attach took | Before: stopped at its work | After: the attach took | After: stopped at its work |
|---|---|---|---|---|
| works every 20 ms | 5.4 to 5.6 s, some 220 works passed meanwhile | 5 of 5 | 0.36 to 0.48 s, 2 to 7 works | 4 of 4 |
| the same, starting a thread and collecting | 5.4 to 5.5 s | 5 of 5 | 0.36 to 0.46 s | 4 of 4 |
| sleeps 8 s, then works once | until the work | 5 of 5 | until the work | 4 of 4 |
| waits for a debugger, then works once | 1.5 to 1.7 s, until it ended | **0 of 5** | 0.39 to 0.51 s | **25 of 25** |
| waits for a debugger, calls `Debugger.Break()`, then works once | 1.0 s | 5 of 5, its Break not told | 1.0 s, at its Break | 20 of 20, one continue after its Break |

- **Only a target that calls `Debugger.Break()` stops by itself.** Attaching gives no stop of its own.
- **The wait was a defect, not only slow.** The target ran on for up to 5 s with no breakpoint set. One that waits for a
  debugger and then works once had its work missed every time. A VSTest host is such a target when the attach lands
  before its own wait (finding 91).
- After the fix omega-ubuntu and omega-windows gave the same: every run at its work, no anomaly
  (0.33 to 0.42 s for a running target, 0.34 to 0.52 s for one that waits and then works).

## The change

- `AttachAsync` pauses the target at once, as the integration tests' own attach already did (`TheWork.RunTo`).
- A `Debugger.Break()` of the target's own is now told: the reply says `stoppedReason: debuggerBreak`, its prompt says the
  breakpoint is set, and `drhook_continue` goes on to it. Until now it was passed over without a word when it came within
  the 5 s, and told when it came later. For a VSTest host this is one call more than before, and what `drhook_launch` and
  other debuggers do.
- The prompt of `drhook_launch` and `drhook_attach` said "stopped at breakpoint" whatever the stop was. It now says which.

`AttachFirstStopTest` holds both; each of its tests failed before the change. In probe 121's real test
runs on omega (three rounds) the VSTest host's own Break is told, and one continue reaches the test's breakpoint.

## The rest of the gap, closed on 2026-12-22

Pausing at once made the time short, not zero. In CI run 51172818917 (Linux arm64) the target had done its only work and
ended before the pause took hold. With 300 ms put between the attach and the pause, omega missed the work 3 of 3 times.

The attach now holds the target itself (`DebugSession.AttachHeld`). mscordbi tells an attach's events one by one, each after
the `Continue` of the one before, and the target is synchronized until the last. The pump holds it at the first,
`CreateProcess`, as `drhook_launch` holds at the entry module's load, and the breakpoint is set there. With the same 300 ms
before the breakpoint is set, omega stopped at the work 5 of 5 times.

On omega the five modes gave 41 of 41 runs at the work with no anomaly, `holds` 25 of 25, and the attach takes as long as
before. A window idle in its native loop is held as well, 5 of 5, and lives on after the detach. `AttachFirstStopTest`'s new
test holds a target for a second and finds its work not done.

What is left is the time from the moment the runtime says a debugger is attached to its synchronization, inside the
runtime; no run has shown a target working in it.

## Records

`135-attach-first-stop/omega-before.txt` (at 6ec9166), `omega-after.txt`, `omega-ubuntu-after.txt` and
`omega-windows-after.txt` (at the change), and `omega-held.txt` (the held attach).
