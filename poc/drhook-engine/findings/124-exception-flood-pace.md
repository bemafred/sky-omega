# Finding 124 — on the macOS x64 runner a caught exception costs about 1 s under a session with no exception breakpoint, so ExceptionStopDefaultTest's target ends after 49 to 51 s, later than the test's 30 s wait, and is not held

**Date:** 2026-12-12
**Status:** **RECORDED**, open. The CI failure's cause is established: the target ends late, not never. Not yet
decided: the test's change, and whether to look further into what a throw costs on macOS.

## The failure

`ExceptionStopDefaultTest` (finding 121, `2fbadde`) failed on the test workflow's macOS x64 runner in both CI runs since
`91f23b3`: 46399213846 (`91f23b3`, 2026-11-30) and 47659575859 (`6c56d75`, 2026-12-06). The other five runners passed
it both times. Both of its tests resume the MTP integration target's `RunThrowCatchLoop` (50 throws, each caught, about
10 ms apart) past MTP's Break, then wait 30 s for its end:
- `AttachAndOwn_MtpTarget_CaughtExceptions_DoNotStopASessionWithNoExceptionBreakpoint`: "Neither a stop nor the target's
  end within 30s."
- `AttachAndOwn_MtpTarget_AFirstChanceExceptionBreakpoint_StopsAtTheThrow_AndItsRemovalRestoresTheDefault`: the stop at
  the first throw came 4.2 s after the Break's resume; after the breakpoint's removal, no end within 30 s.

## What was run

[`124-exception-flood-pace.cs`](../124-exception-flood-pace.cs) runs the first test's sequence against the same target,
spawned as the test spawns it, with no exception breakpoint, and waits 300 s for the end instead of 30. Each throw's
phases are stops that `WaitForStop` resumes by itself and the event sink does not see. Each throw's first callback,
`ICorDebugManagedCallback::Exception`, is informational and does reach the sink, so it times the throws.
- omega (macOS 27.0.1 arm64, .NET 10.0.9, 18 cores), at `a37b987`: 10 attempts.
- The Linux and macOS runners (.NET 10.0.16), at `eba1f21`, `drhook-probe.yml`'s `124-exception-flood-pace` (CI run
  48956078207): 5 attempts each.

## Results

Every target ended by itself, 25 of 25, and no session saw a stop before the end.

| | cores | the end after the Break's resume | the 52 throws, first to last | per throw |
|---|---|---|---|---|
| Linux x64 runner | 4 | 1.50 to 1.94 s | 1.1 to 1.3 s | 22 to 26 ms |
| Linux arm64 runner | 4 | 1.56 to 1.60 s | 1.15 to 1.17 s | 23 ms |
| omega, macOS arm64 | 18 | 5.00 to 5.12 s | 4.7 to 4.8 s | 92 to 94 ms |
| macOS arm64 runner | 3 | 11.9 to 16.4 s | 10.8 to 15.7 s | 210 to 310 ms |
| macOS x64 runner | 4 | **48.6 to 51.0 s** | 47.5 to 49.6 s | 930 to 970 ms |

Without a debugger the loop takes about 0.5 s (10 ms a throw).

## What this establishes

- **The macOS x64 failure is a late end, not a held target.** There the 50 throws take 48 to 50 s under a session, and
  the test waits 30. Every end came, 5 of 5, evenly paced, with no quiet longer than 1.7 s.
- **A caught exception costs about 1 s on the macOS x64 runner,** about 0.25 s on the macOS arm64 runner, about 90 ms on
  omega, and about 12 ms over the loop's own 10 ms on the Linux runners.
- **The macOS arm64 runner passes with about a 2× margin** (16.4 s of 30), so its pass is not a wide one.

## Not established

- **Where a throw's time goes on macOS.** Each throw is several stops and continues. DrHook's resume path has no sleep
  or poll that would explain it. One candidate, not tested: how mscordbi reads the target's memory. Finding 102 found
  that on macOS, a target started through its own apphost, as this one is, is read over the debugger transport, so each
  read is a round trip to the target's runtime. A `dotnet`-hosted target is read directly on the runners. Linux reads
  this target directly: it is a descendant of the debugger.
- What other .NET debuggers cost per caught exception on macOS.

## Next (proposed, not decided)

1. The test: wait for the end within the test's own limit instead of 30 s, or have the test's target throw fewer times.
2. Probe 124 with the same target hosted by `dotnet` on the macOS runners, to see whether the read path is the cost.

Records: [omega](124-exception-flood-pace/omega-a37b987.txt); the runners,
[Linux x64](124-exception-flood-pace/runner-linux-x64-eba1f21.txt),
[Linux arm64](124-exception-flood-pace/runner-linux-arm64-eba1f21.txt),
[macOS arm64](124-exception-flood-pace/runner-macos-arm64-eba1f21.txt) and
[macOS x64](124-exception-flood-pace/runner-macos-x64-eba1f21.txt).
