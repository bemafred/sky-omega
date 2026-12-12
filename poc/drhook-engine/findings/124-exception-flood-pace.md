# Finding 124 — on the macOS x64 runner a caught exception costs about 1 s under a session with no exception breakpoint, so ExceptionStopDefaultTest's target ends after 49 to 86 s, later than the test's 30 s wait, and is not held; started through `dotnet` instead of its apphost, the same target ends after 5 s

**Date:** 2026-12-12
**Status:** **RECORDED**, open.
- The CI failure's cause is established: the target ends late, not never.
- The test now waits for the end within its own 120 s limit (`7de318d`).
- On the macOS runners a throw costs about 4 times (macOS arm64) and about 16 times (macOS x64) as much, in medians,
  when the target is started through its apphost as when `dotnet` hosts it. Whether the cost is how the debugger reads the target is not established.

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
- The same target started two ways: through its apphost, as the test starts it, and hosted by `dotnet`, the probe's own
  runtime's host (`7d6fe40`, a third argument). On omega, 5 attempts each. On the runners at `0385a4f` (CI run
  49002924319), 5 attempts each way, one after the other.

## Results

Every target ended by itself, 80 of 80, and no session saw a stop before the end. (The first version of this finding
said 25 of 25 for the first 30.)

Through the apphost, at `eba1f21`:

| | cores | the end after the Break's resume | the 52 throws, first to last | per throw |
|---|---|---|---|---|
| Linux x64 runner | 4 | 1.50 to 1.94 s | 1.1 to 1.3 s | 22 to 26 ms |
| Linux arm64 runner | 4 | 1.56 to 1.60 s | 1.15 to 1.17 s | 23 ms |
| omega, macOS arm64 | 18 | 5.00 to 5.12 s | 4.7 to 4.8 s | 92 to 94 ms |
| macOS arm64 runner | 3 | 11.9 to 16.4 s | 10.8 to 15.7 s | 210 to 310 ms |
| macOS x64 runner | 4 | **48.6 to 51.0 s** | 47.5 to 49.6 s | 930 to 970 ms |

Without a debugger the loop takes about 0.5 s (10 ms a throw).

The two ways of starting the target, at `7d6fe40` on omega and `0385a4f` on the runners. Per throw is the time from
the first throw to the last, over 51.

| | the end, apphost | the end, `dotnet` | per throw, apphost | per throw, `dotnet` |
|---|---|---|---|---|
| Linux x64 runner | 1.64 to 1.98 s | 1.61 to 1.66 s | 24 to 29 ms | 24 to 25 ms |
| Linux arm64 runner | 1.51 to 1.57 s | 1.54 to 1.61 s | 22 ms | 22 to 23 ms |
| omega, macOS arm64 | 4.80 to 5.16 s | 5.05 to 5.10 s | 89 to 95 ms | 94 ms |
| macOS arm64 runner | 12.3 to 13.9 s | 3.2 to 3.8 s | 230 to 257 ms | 55 to 65 ms |
| macOS x64 runner | **56.6 to 85.9 s** | 4.5 to 5.1 s | 1,078 to 1,614 ms | 71 to 82 ms |

## What this establishes

- **The macOS x64 failure is a late end, not a held target.** There the 50 throws take 48 to 50 s under a session, and
  the test waits 30. Every end came, 5 of 5, evenly paced, with no quiet longer than 1.7 s.
- **A caught exception costs about 1 s on the macOS x64 runner,** about 0.25 s on the macOS arm64 runner, about 90 ms on
  omega, and about 12 ms over the loop's own 10 ms on the Linux runners.
- **The macOS arm64 runner passes with about a 2× margin** (16.4 s of 30), so its pass is not a wide one.
- **On the macOS runners the cost follows how the target is started.** Hosted by `dotnet`, a throw costs 55 to 82 ms,
  close to omega's; through its apphost, in medians, about 4 times that on the macOS arm64 runner and about 16 times on
  macOS x64. Linux
  and omega show no difference between the two.
- **The macOS x64 runner's apphost cost varies between runs:** 930 to 970 ms a throw at `eba1f21`, 1,078 to 1,614 ms at
  `0385a4f`. Its longest end, 85.9 s, is within the test's 120 s limit, but not by a wide margin.

## Not established

- **Where a throw's time goes on macOS.** Each throw is several stops and continues. DrHook's resume path has no sleep
  or poll that would explain it. The difference follows the line finding 101 drew: on the macOS runners, a target
  started through its own apphost is read over the debugger transport, each read a round trip to the target's runtime,
  and a `dotnet`-hosted one directly; on omega both are read over the transport, and both cost the same. So the
  transport is the candidate. It is not shown: omega reads over the transport at about 90 ms a throw, close to the
  runners' direct reads, so the transport alone does not explain 1 s a throw, unless it is much slower on the runners.
- What other .NET debuggers cost per caught exception on macOS.

## Next (proposed, not decided)

1. CI at `0385a4f` (run 49002917371) shows whether the test passes on macOS x64 within its 120 s.
2. If its margin is too small: start the test's target hosted by `dotnet`, or have it throw fewer times.

Records: on omega, [the apphost](124-exception-flood-pace/omega-a37b987.txt) and
[both ways](124-exception-flood-pace/omega-7d6fe40.txt); the runners through the apphost at `eba1f21`,
[Linux x64](124-exception-flood-pace/runner-linux-x64-eba1f21.txt),
[Linux arm64](124-exception-flood-pace/runner-linux-arm64-eba1f21.txt),
[macOS arm64](124-exception-flood-pace/runner-macos-arm64-eba1f21.txt) and
[macOS x64](124-exception-flood-pace/runner-macos-x64-eba1f21.txt); both ways at `0385a4f`,
[Linux x64](124-exception-flood-pace/runner-linux-x64-0385a4f.txt),
[Linux arm64](124-exception-flood-pace/runner-linux-arm64-0385a4f.txt),
[macOS arm64](124-exception-flood-pace/runner-macos-arm64-0385a4f.txt) and
[macOS x64](124-exception-flood-pace/runner-macos-x64-0385a4f.txt).
