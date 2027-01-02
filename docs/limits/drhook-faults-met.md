# DrHook: the faults met, where, and whose they are

**Drafted:** 2027-01-02, for Martin's reading. Read from the findings, DRHOOK.md and the runs they name; nothing was run for it.
**Last reviewed:** 2027-01-02

One row for each fault that is met under DrHook and is not DrHook's to mend, or whose cause is not known. It answers four
questions: what does not work on which platform, what waits for a fix in .NET, what only a load test has provoked, and what
matters in an ordinary debugging session. A fault of DrHook's own is mended and is not here.

**Met by** says how a fault was come upon:
- *use*: a debugging session as anyone would drive one;
- *the suite*: the integration tests as every push runs them;
- *load*: a probe or a proving test built to provoke it, with many threads or many thousand rounds.

**In an ordinary session** says what it costs there:
- *ends the work*: the program dies or the session is lost, and the reply says why;
- *misleads*: an answer that is wrong and not marked as such;
- *costs a repeat*: marked or harmless; the step or the launch is done again;
- *avoided*: DrHook does not go there any more;
- *not met*: seen under load or on a runner only.

## .NET's, and with Microsoft

| Fault | Platform | Issue | Met by | How often | In an ordinary session | What DrHook does |
|---|---|---|---|---|---|---|
| A program on .NET 10 dies at a new thread's first call, under any debugger ([178](../../poc/drhook-engine/findings/178-the-runtime-ends-a-debugged-program-at-a-threads-first-call.md)) | Linux arm64, .NET 10.0.16; not seen on .NET 11 | [139287](https://github.com/dotnet/runtime/issues/139287), opened by others; two comments of ours | use | 1 to 5 launches of 100; none of 900 with `DOTNET_TieredCompilation=0` | **ends the work**: `targetExit` says `killed by signal 11`, not sent by DrHook | says how the program ended; DRHOOK.md names the setting, and CI runs with it |
| A program that starts threads while it collects stalls for seconds, under any debugger ([129](../../poc/drhook-engine/findings/129-gc-stall.md)) | seen on macOS arm64, .NET 10; not in 35 runs on .NET 11.0.1 | [139676](https://github.com/dotnet/runtime/issues/139676) | use | 4 to 47 s in every run of probe 129's target | costs time: the program stands, then goes on | the monitor beside a session counts collections (ADR-019); nothing prevents it |
| .NET's own step ends the program when other threads run the stepped method ([177](../../poc/drhook-engine/findings/177-a-step-among-threads-ends-the-program.md)) | Windows arm64, .NET 10.0.16 and 11.0.1 | [139968](https://github.com/dotnet/runtime/issues/139968) | load | see the finding | **avoided** from 1.14.0's prereleases on; 1.13.0 and earlier can meet it | steps by breakpoints of its own there (ADR-024) |
| A thread of the program is left where there is no instruction, and the program can neither halt nor end ([180](../../poc/drhook-engine/findings/180-a-target-that-does-not-halt-for-an-evaluation.md)) | Windows arm64, GitHub's runner; not met on omega-windows; .NET 10 and 11 | the place of [139968](https://github.com/dotnet/runtime/issues/139968); not reported by itself | load | 12 of 33 and 11 of 41 passes of the proving tests (run 53177900358) | not met. There it **ends the work**: `debuggerLost`, naming the thread | reads the thread from outside and says so; a test that meets it ends as inconclusive |
| A hit is told after its thread has run on ([179](../../poc/drhook-engine/findings/179-a-hit-told-after-its-thread-ran-on.md)) | macOS, Linux and Windows arm64; .NET 10.0.16 and 11.0.1 | [140103](https://github.com/dotnet/runtime/issues/140103) | load | about 1 session of 130 to 400 of probe 180 | **costs a repeat**: the stop's `detail` says where the thread is | names it in the stop and as an anomaly; does not judge a condition there |
| A detach closes one of the program's own handles ([119](../../poc/drhook-engine/findings/119-detach-closes-a-handle.md), [118](../../poc/drhook-engine/findings/118-held-after-detach.md)) | Windows x64 and arm64 | [138451](https://github.com/dotnet/runtime/issues/138451) | load: a busy program attached to | a handle value closed in 30 of 40 detaches of probe 119; it harms when the program has taken that value meanwhile | not met. A busy attached program can fail a write, crash or be held | accepted as a limit on 2026-11-28 (ADR-016 6.6) |

## .NET's, and not reported

| Fault | Platform | Met by | How often | In an ordinary session | What DrHook does |
|---|---|---|---|---|---|
| A debugger process debugs one version of .NET for its whole life ([86](../../poc/drhook-engine/findings/86-debugger-locked-to-one-runtime-version.md)) | all | use | always | **avoided** through drhook-mcp | a debugger worker for each session (ADR-016 6.7). A host that drives the engine in its own process still has it |
| A launch never reaches its first stop: the runtime's first message is lost while the transport opens ([125](../../poc/drhook-engine/findings/125-teardown-order-loop.md)) | seen on Linux arm64 | load: many launches | about 1 launch of 1,700 on omega-ubuntu; none of 2,000 elsewhere | **costs a repeat**, which DrHook makes | launches once more by itself and says so |
| When the program dies while the debugger reads it, the debugger's read does not return, and the program's end is not delivered ([100](../../poc/drhook-engine/findings/100-orphaned-transport-read-holds-dac-lock.md), [105](../../poc/drhook-engine/findings/105-dll-pal-never-rechecks-a-waited-process.md)) | macOS, Linux | load: a kill placed inside a read | see the findings | **ends the work**: `debuggerLost` with `exitNotDelivered` within 2 s, and how the program ended | the worker is discarded and the next session has a fresh one |
| On Unix the debugger library collects the program's exit status before DrHook reads it ([87](../../poc/drhook-engine/findings/87-dual-reaper-race.md)) | macOS, Linux | the suite | counted in each run's summary of known causes | how the program ended is told as not known | says so, and why |
| A runtime held at a stop does not finish a sampling request ([143](../../poc/drhook-engine/findings/143-snapshot-of-a-held-runtime.md)) | all | use | always | **avoided**: `drhook_snapshot` refuses its own session's program at a stop (`heldAtAStop`) | refuses, and says what to do |
| Two diagnostics requests that overlap silence a program's diagnostics until it is restarted ([157](../../poc/drhook-engine/findings/157-two-clients-at-once.md)) | Windows, .NET 10 and 11 | when another tool asks the same program | see the finding | `drhook_snapshot` says `notAnswering`; debugging goes on | its own requests take turns; DRHOOK.md says not to use two tools at once |
| .NET 11 answers a trace session's open before the session is in force ([158](../../poc/drhook-engine/findings/158-a-session-answered-before-it-is-in-force.md)) | macOS arm64 7 of 4,430 sessions; Linux arm64 1,141 of 1,398 | the suite | as given | **avoided** | the monitor waits for the answer to a second request |
| The first breakpoint after an attach is lost when a pause is sent before the attach is answered, and taking it away crashes the program ([172](../../poc/drhook-engine/findings/172-a-breakpoint-the-debugger-has-no-name-for.md)) | Windows | load: a host that drives the engine itself | 4 of 694 first rounds on omega-windows | **avoided**: `drhook_attach` sends no such pause | holds the program at the attach |
| A native fault and `abort()` give no stop before the program dies ([104](../../poc/drhook-engine/findings/104-crash-boundary.md)) | macOS, Linux | use | always | the program's end is told with its signal, and there is no stop to look at | says how it ended; an unhandled managed exception does stop |

## Cause not known

| What was seen | Platform | Met by | How often | In an ordinary session |
|---|---|---|---|---|
| A step passes its end, or is told the breakpoint it stands at once more ([181](../../poc/drhook-engine/findings/181-a-step-passes-its-end-on-macos.md)) | macOS arm64; none on Windows arm64 or Linux arm64 | load | 1 of 134,768 of .NET's own steps, which DrHook uses there | not met. It would **mislead** for one step: the stop is real, and one statement further than asked |
| A thread gets stuck while it passes a breakpoint ([169](../../poc/drhook-engine/findings/169-a-thread-stuck-passing-a-breakpoint.md)) | Windows arm64, GitHub's runner | load: a step over a recursion 400 deep | 1 of 226 and 3 of 648 steps | not met. It may be the fault of finding 180, which is read and told now; that is not shown |
| A step told no end in 20 s | Windows arm64, .NET 10 | load: proving run 53245722107 | once; none in 39,960 steps of probe 185 | not met |
| A program's end was not told within 20 s | Windows arm64 | the suite: Build and test 53264938184 | once | not met. The test says more since `e049f9d0` |
| The test host's own process died with exit 139 | Linux arm64 | the suite: Build and test 53130747648 | once; not reproduced on omega-ubuntu | not met. Through drhook-mcp it would be a lost worker, which is discarded |
| `GcMonitorTest` met its limit | Windows arm64 | the suite: Build and test 53178101893 | once | not met |
| A session's end during a flood of exceptions did not return ([123](../../poc/drhook-engine/findings/123-dispose-in-the-flood.md)) | Linux x64, GitHub's runner | the suite | twice in about 29 runs in November; none in 2,840 attempts since | not met |
| The runtime never finished suspending a thread in a tight loop, and the process stood still ([139](../../poc/drhook-engine/findings/139-suspension-never-completes.md)) | macOS arm64, .NET 10.0.16 | the unit tests | once | not met |
| A caught exception costs about a second under a session when the program is started through its own executable ([124](../../poc/drhook-engine/findings/124-exception-flood-pace.md)) | macOS x64, GitHub's runner | the suite | every run there | not met on a machine of ours |
| After `drhook_capture_visual` the captured program's window was left hung | macOS arm64 | use | 1 of 41 captures on 2026-06-29; none in 30 more | **ends the work** for that program: it has to be restarted |
| Two older failures of single tests: a step into that ended at no line (Linux x64), and a program held after its session (Windows x64) | GitHub's runners | the suite | once each | not met |

## What it says

- **Of .NET's faults, one is met in ordinary use and ends the work:** the death of a .NET 10 program on Linux arm64.
  Microsoft has it, and .NET 11 has not shown it.
- **Windows arm64 has the most:** four of the eleven rows without a cause, and two of .NET's that are with Microsoft.
  GitHub's runner shows more of them than omega-windows does.
- **Most rows were provoked.** Of the eleven without a cause, one was met in use, and that one once.

## Keeping it

A row is added when a finding names a fault that stays. A row goes when the fault is mended, or when .NET's fix has been
seen to hold; then what DrHook built around it can go too. It is read again before each release.
