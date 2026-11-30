# Finding 121 — a test run debugged through drhook-mcp ends by itself and reports, and DrHook stays usable; with no exception filter armed, every phase of every exception stopped the session, and now only an unhandled one does

**Date:** runs and record 2026-11-30
**Status:** **RECORDED** on omega (macOS 27.0.1 arm64, .NET 10.0.9), omega-ubuntu (Ubuntu 26.04.1 arm64, Microsoft's
.NET 10.0.14 in `~/.dotnet`) and omega-windows (Windows 11 26200 arm64, .NET 10.0.15) at `deb6bda`, and elite (Ubuntu 26.04.1 x64, Microsoft's .NET 10.0.13) at `7c91d6d`, which only adds
`PublishAot=false` to the probe ([elite](#elite)).
20 rounds of the three scenarios on each, 60 sessions; RESULT(0) on all four. drhook-mcp was built at the probe's
commit, whose DrHook source is `17737f9`'s. On the six runners at `39abbda`, 10 rounds (CI run 46345472604,
2026-11-30): RESULT(0) on five, 30 of 30 each; on macOS x64, after round 1's own-host session hung inside its own test,
no later session could launch or attach within drhook-mcp's 30 s bound ([On the runners](#on-the-runners-2026-11-30)).
Martin then decided the exception default (2026-11-30): with no exception breakpoint armed, only an unhandled exception
stops a session (`2fbadde`). Probe 121 at `ee538c0` on omega, omega-ubuntu and omega-windows: RESULT(0), 60 of 60
each, and no exception stop after the clear ([The default since `2fbadde`](#the-default-since-2fbadde)).

## Why

ADR-016 6.1 decided the session end for a failing test, under MTP or VSTest: "remove the breakpoints and continue to
the end of the run". It was decided without a measurement ("Step 2's scenarios have not run"). Step 2 also names
DrHook's own test host as a target, and the development milestones ask that a natural end never leaves the debugger
unusable, N of N in Step 2's probes. Each session now runs in a worker of its own (6.7), so the probe drives the real
drhook-mcp rather than `DebugSession` in a process of its own, as probe 102 did.

## What was run

[`121-test-run-end.cs`](../121-test-run-end.cs) is an MCP client of drhook-mcp, over stdio as Claude Code speaks to it.
One drhook-mcp serves every session. Each round runs three scenarios:

- **mtp:** `drhook_launch` of the probe's MSTest.Sdk target, which has one test that passes and one that fails, with
  the breakpoint in the failing test.
- **vstest:** the probe starts `dotnet test` of its xunit target, which has the same two tests, with
  `VSTEST_HOST_DEBUG=1`. It then calls `drhook_attach` to the testhost pid that `dotnet test` prints, with the breakpoint
  in the failing test.
- **own:** `drhook_launch` of DrHook's own integration-test host, filtered to
  `AttachDisposeTest.AttachAndOwn_MtpTarget_BriefWork_NaturalExit`, with the breakpoint at the test's first statement.
  The host is a debugger itself: its test attaches DrHook.Engine to an MTP target of its own, under the outer DrHook.

Each session:
- runs to the breakpoint;
- reads a local;
- calls `drhook_break_clear`;
- continues to the end of the run, and continues again after each exception stop;
- drains the console and the anomalies, and checks that the target is gone.

The header has the hypothesis for each scenario, including the number of exception stops it expected; the first runs
below set those expectations.

## The first runs (omega, one round each)

- **The first, with the break lines misplaced by the probe.** Each target's header comment named the marker, so the
  breakpoints went to lines 1 and 2. Even so, it showed something: after the clear, a continue stopped at a first-chance
  exception, in xunit's `Assert.Equal` and in the own host's work.
- **The second, with the lines right.** It stopped 8 times after the clear in each scenario. It also read the attached
  testhost's end as `unknown`. A process that is not DrHook's child has an exit status only its parent can read
  (`ProcessLifetime`), so on Linux and macOS DrHook cannot read the attached testhost's code; on Windows the process
  handle gives it.
- The hypothesis was written from these two runs, before the record runs.

## elite

- **The first attempt there, at `deb6bda`, did not build.** A file-based app is AOT by default and so references
  `Microsoft.DotNet.ILCompiler`. NuGet's audit on elite (SDK 10.0.402) reports that package's 10.0.13 as vulnerable
  (NU1903), and the repository's warnings-as-errors makes that a failure. `7c91d6d` sets `PublishAot=false`, as probe 102
  does; the probe does not publish, and nothing it runs changes.
- **The run at `7c91d6d` (03:56:58 to 04:04:02 CET) ran with almost no inotify watches left to the user.** From 03:55,
  mercuryd, started as a systemd unit at 03:53:55 with "/" as its content root, held 65,118 of the 65,536 watches
  (sky-zbook's measurement, from `/proc/<pid>/fdinfo`). No inotify, watcher or `ENOSPC` error appears in the probe's
  output or in drhook-mcp's stderr, and every session was as predicted.

## Results

| | omega | omega-ubuntu | omega-windows | elite |
|---|---|---|---|---|
| sessions as predicted | 60 of 60 | 60 of 60 | 60 of 60 | 60 of 60 |
| mtp: the end | exited 2, "failed: 1, succeeded: 1", 20 of 20 | the same, 20 of 20 | the same, 20 of 20 | the same, 20 of 20 |
| vstest: the testhost's end; `dotnet test` | `unknown`; exit 1, "Failed: 1, Passed: 1", 20 of 20 | the same, 20 of 20 | exited 0; the same, 20 of 20 | `unknown`; the same, 20 of 20 |
| own: the end | exited 0, "failed: 0, succeeded: 1", 20 of 20 | the same, 20 of 20 | the same, 20 of 20 | the same, 20 of 20 |
| exception stops after the clear, per session | 8 in each | 8; own: 16 in 16 of 20 | 8 in each | 8; own: 16 in one, 14 in one |
| the VSTest host's own Break | none, 0 of 20 | 0 of 20 | 0 of 20 | 0 of 20 |
| a session: mtp, vstest, own | 1.7–2.3, 2.3–2.4, 2.8–3.4 s | 0.7–0.8, 2.6–2.7, 1.9–2.1 s | 1.0–1.5, 2.3–2.7, 3.6–4.7 s | 3.2–3.7, 7.8–12.9, 5.8–6.4 s |
| anomalies; targets left running | none; none | none; none | none; none | none; none |

So 6.1's end for a test run holds on these machines:
- each run ended by itself and reported as it does without a debugger;
- nothing was left running;
- every next session in the same drhook-mcp started and succeeded.

DrHook's own test host ran its inner debug session under the outer one, and that test passed, 80 of 80 on the four
machines.

The VSTest host's own Break never came. Its debugger hold calls `Debugger.Break` once it sees a debugger. An attach that
lands before the hold gets no Break (finding 91), and every attach here landed before it.

## Every exception stops the session while no exception filter is armed

After the clear, each session stopped once per exception phase:

- **mtp, 8 stops.** MSTest's `Assert.ReportAssertFailed` threw the assertion. The exception was then thrown again in
  `MethodBaseInvoker.InvokeWithNoArgs`, `TaskAwaiter.ThrowForNonSuccess` and `Task.ThrowIfExceptional`. Each throw
  stopped at FirstChance and again at CatchHandlerFound.
- **vstest, 8 stops.** xunit's `Assert.Equal` threw, then `MethodBaseInvoker.InvokeWithNoArgs`, then
  `ExceptionDispatchInfo.Throw` twice; each twice.
- **own, 8 stops.** The test passed; the platform's own cancellation threw: `CancellationToken.
  ThrowOperationCanceledException`, `SemaphoreSlim.WaitCore`, `TaskAwaiter.ThrowForNonSuccess` and
  `Task.ThrowIfExceptional`; each twice.
  - On omega-ubuntu, 16 of 20 own sessions stopped 16 times: two more exceptions, each thrown at
    `Interop.ThrowExceptionForIoErrno` and again at `SafeFileHandle.Open`, twice each. These are file opens in the host
    that fail and that the host catches. Which code opens the files was not read.
  - On elite, 2 of 20 own sessions had more stops. One had the same two opens (16 stops). The other (14 stops) had one
    such open and one failing read, in `OSFileStreamStrategy.Read`.
- Every one of these exceptions was caught by the run itself. None was unhandled.

So "continue to the end" took 9 continues in each session here, and 17 in those own sessions.

**Why, read in the engine** (`17737f9`):
- `DebugSession.WaitForStop` returns every exception stop, of every phase, while no exception filter is armed
  (`_exceptionFilters.Count == 0`). Its own comment calls this "the legacy behavior probes 26/27 rely on".
- Once a filter is armed, a stop that matches none is resumed inside the wait, and the operator never sees it.

**What the operator is told:**
- DRHOOK.md says nothing of this default.
- `drhook_break_exception` is described as "an exception breakpoint that stops execution when an exception of the
  specified type is thrown". That reads as no exception stops until one is armed.
- Its idiom `typeName='*' phase='unhandled'` is described as "break only on unhandled exceptions". Arming it does give
  that, since every other exception stop is then resumed.
- `drhook_break_clear` clears the exception filters too, so after it the session is back to stopping at every phase of
  every exception. Clearing the breakpoints can thus make a session stop more often, not less.

## On the runners (2026-11-30)

Probe 121 at `39abbda`, 10 rounds of the three scenarios, on the six GitHub runners (CI run 46345472604,
`drhook-probe.yml`, .NET 10.0.15):

| | Linux x64 | Linux arm64 | macOS x64 | macOS arm64 | Windows x64 | Windows arm64 |
|---|---|---|---|---|---|---|
| result | RESULT(0) | RESULT(0) | RESULT(1); the job ran to its 30 min limit | RESULT(0) | RESULT(0) | RESULT(0) |
| sessions as predicted | 30 of 30 | 30 of 30 | 2 of 30 | 30 of 30 | 30 of 30 | 30 of 30 |
| exception stops after the clear | 8; own 8 to 16 | 8 | 8; own 12 | 8 | 8 | 8 |

**On macOS x64, nothing after round 1's own-host session could start.**
- Round 1's mtp and vstest sessions were as predicted.
- Its own-host session stopped at the breakpoint and read the local. After the clear, the host's run ended, exit 2, after
  12 exception stops: among them failed socket reads in the host's test platform (`AwaitableSocketAsyncEventArgs`,
  `ReadAsyncInternal`).
  - The host's test had failed: "timed out after 120000ms". Its inner DrHook session, attaching to an MTP target of
    its own under the outer debugger, did not finish in 120 s.
  - On the four machines and the other five runners, that inner session passed 120 of 120.
- **Every later session failed, 27 of 27, the same way.** Its worker's `drhook_launch` or `drhook_attach` had run 30.4
  to 30.6 s when drhook-mcp suspected the worker and discarded it (`WorkerSuspected`, `WorkerDiscarded`, as 6.8
  decides).
  - The next session's fresh worker failed the same way, whatever the target: the MTP target, the VSTest testhost, or
    the own host.
  - drhook-mcp itself went on answering every request, and ended when its stdin closed.
  - The VSTest runs then waited for a debugger. Each was ended by the probe 60 s after its session, and each testhost
    was ended by pid.
- So something outlived round 1 outside drhook-mcp and outside any worker, and kept every new worker from launching or
  attaching on that runner. What it was is not in the record:
  - neither the probe nor drhook-mcp reads the processes left on the machine or the debugger's files there;
  - drhook-mcp's stderr has only its request log.
- The other runners, Linux x64 and Windows x64 among them, did not show it.

## The default since `2fbadde`

Martin, asked about the default this finding proposed, 2026-11-30: "As you recommended."
- `DebugSession.WaitForStop`, with no exception filter armed, now returns only `Exception(Unhandled)`. Every phase of a
  caught exception is resumed inside the wait, as a stop that matches no armed filter already was.
- An exception breakpoint asks for the others. `typeName="*"` with `phase="first-chance"` stops at every throw.
- `drhook_break_clear` returns the session to the default.
- DRHOOK.md and `drhook_break_exception`'s description say so.

`ExceptionStopDefaultTest`, two integration tests against the MTP target's 50 caught exceptions:
- With no breakpoint, they do not stop the session.
- With `*` at first-chance, it stops at the first throw (`System.InvalidOperationException`), and after the breakpoint's
  removal it runs to the target's end.
- With the old default put back, both fail. The integration suite passes on omega in a clone at `2fbadde`, 38 of 39
  (1 Windows-only skip).

Probe 121 at `ee538c0` expects no exception stop after the clear. On omega, omega-ubuntu and omega-windows:
- RESULT(0), 60 of 60 each;
- 0 exception stops after the clear in every session;
- the continue after the clear reported each run's end;
- everything else as at `deb6bda`.

## What this establishes

- On macOS arm64, Linux arm64, Windows arm64 and Linux x64 (elite), 6.1's end for a test run ends the run by itself and
  leaves DrHook usable, 60 of 60 sessions on each. That holds through drhook-mcp, a worker per session, for MTP, for
  VSTest's attached testhost, and for DrHook's own test host debugging a target of its own.
- Until `2fbadde`, a test run's end cost one continue per exception phase in the run, caught or not. A failing test
  always throws at least once, so the case was the ordinary one, not an edge.
- That default was not documented, and it did not match what the exception tool's description implied. Since `2fbadde`
  only an unhandled exception stops a session with no exception breakpoint, and the end takes one continue, 180 of 180
  on three machines.

## Not established

- ~~The runners, Linux x64 and macOS x64 among them.~~ Run 2026-11-30 (above): RESULT(0) on five.
- What kept every new worker from launching or attaching on the macOS x64 runner after round 1's own-host session, and
  whether that session's hang is its cause or another symptom. Also: what hung the inner session there, an attach of
  DrHook.Engine under the outer debugger. Both macOS runners read a dotnet-hosted target directly (probe 102), and
  macOS arm64 passed 30 of 30, so the read path alone does not explain it.
- What other .NET debuggers stop at by default (Rider, Visual Studio, VS Code's C# debugger). Not read here; Rider is
  the reference for correctness (ADR-016, "DrHook as a debugger and as a debug target").
- An MSTest or xunit timeout expiring while a test is held at a stop (ADR-016's scenario table: not established for
  MSTest and xunit v3). The stops here were short.
- A VSTest hold that gets its Break: no attach here landed after the hold began.
- Which of the own host's code opens the files that fail on omega-ubuntu.

## Next (proposed, not decided)

1. ~~Martin's decision on the default exception stops.~~ Decided 2026-11-30 and built in `2fbadde` (above).
2. ~~The runners.~~ Run 2026-11-30 (above). On macOS x64, next: the probe lists the processes left after each
   session and the debugger's files in the temp directory, and takes the scenarios one at a time, so that a run without
   the own-host session shows whether it is the trigger.
3. ADR-016 6.1: the failing-test row's evidence, from this finding.

Records: [omega](121-test-run-end/omega-deb6bda.txt), [omega-ubuntu](121-test-run-end/omega-ubuntu-deb6bda.txt),
[omega-windows](121-test-run-end/omega-windows-deb6bda.txt), [elite](121-test-run-end/elite-7c91d6d.txt); the runners:
[Linux x64](121-test-run-end/runner-linux-x64-39abbda.txt), [Linux arm64](121-test-run-end/runner-linux-arm64-39abbda.txt),
[macOS x64](121-test-run-end/runner-macos-x64-39abbda.txt), [macOS arm64](121-test-run-end/runner-macos-arm64-39abbda.txt),
[Windows x64](121-test-run-end/runner-windows-x64-39abbda.txt),
[Windows arm64](121-test-run-end/runner-windows-arm64-39abbda.txt); with the new default:
[omega](121-test-run-end/omega-ee538c0.txt), [omega-ubuntu](121-test-run-end/omega-ubuntu-ee538c0.txt),
[omega-windows](121-test-run-end/omega-windows-ee538c0.txt).
