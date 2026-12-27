# Finding 154 — a step is lost where the machine loses the processor's single-step flag

**Status:** cause found 2026-12-24, below DrHook and .NET. Since 2026-12-25 DrHook sets breakpoints of its own beside a step on Windows arm64 and
says when one of them ended it ([ADR-021](../../../docs/adrs/drhook/ADR-021-a-step-the-machine-loses.md)). A step can still be lost or stuck where they do not reach ([finding 169](169-a-thread-stuck-passing-a-breakpoint.md)).
Seen on GitHub's Windows arm64 runner (Windows 10.0.26200, 4 cores, target on .NET 10.0.16) and on no other machine.

## What was seen

A step over is asked for, DrHook reports no error, and the stop does not come. First in CI run 51412036472 on 2026-12-23
(`LineSteppingTest.AStepOver_PassesOverTheLoopsHiddenCode`), then with probe 149, with the debugger on .NET 11 and on
.NET 10. The target ran on to its natural end.

Probe 153 steps, and sets breakpoints, some hundred times a second, in a loop that sleeps 1 ms and in one that does not:

| Machine | Steps lost | Breakpoints lost |
|---|---|---|
| Windows arm64 runner, run 51544467530 | 5 of 177,469 with the sleep; 1 without, where that part ended | 0 of 315,175 |
| Windows arm64 runner, run 51551356213 | 10 of 157,237 with the sleep, 9 of 281,430 without | 0 of 209,882 |
| the other five runners, both runs | 0 of 4,884,020 steps and breakpoints together | |
| omega-windows (Windows 10.0.26300 arm64, a VM on omega) | 0 of 561,127 | 0 of 80,579 |

What the target does after a lost step, in the second run:

- **With the sleep, 10 of 10:** a pause is answered, with the loop's thread in `Thread.Sleep`, and a new breakpoint is hit.
- **Without it, 9 of 9:** a pause has no answer in 10 s. The session cannot stop its target.

## The cause

.NET steps by single instructions. On Linux and macOS arm64 it emulates one with a breakpoint (`FEATURE_EMULATE_SINGLESTEP`,
`src/coreclr/clrdefinitions.cmake`, inside `CLR_CMAKE_TARGET_UNIX`); on Windows arm64 it sets the processor's own flag, bit 21
of the status register (`SetSSFlag`, `src/coreclr/debug/inc/arm64/primitives.h`). Read at v10.0.16.

Probe 154 is a C program with neither DrHook nor .NET. It sets that flag in an exception's context and looks whether
`STATUS_SINGLE_STEP` comes:

| Machine | Rounds | Without the exception |
|---|---|---|
| Windows arm64 runner, run 51551328915 | 198,437,773 | **152** |
| the same, run 51724803801 the day after | 177,845,659 | **105** |
| Windows x64 runner, run 51551328915 | 64,224,851 | 0 |
| omega-windows, the runner's own program | 63,748,193 | 0 (about 49 at the runner's rate) |
| omega-windows, built there with LLVM MinGW | 14,110,647 | 0 |

With the flag left out on purpose in one round of 1,000, the probe told of 801 of 801.

## The two machines

| | GitHub's runner | omega-windows |
|---|---|---|
| Windows | 11 Enterprise 25H2, build 26200.10251 (read on it) | Pro 26H2, build 26300.10251 |
| Virtual machine | Hyper-V on Azure (firmware Hyper-V UEFI Release v4.1), image `windows-11-vs2026-arm64` 20261213.244 | Parallels Desktop 1.26.4 on macOS 27.0.1 |
| Processor | Microsoft Cobalt 100 (`MIDR` 0x410FD490) | Apple M5 Max; the guest is told "Apple Silicon" |

The two builds are one Windows. 24H2 (26100), 25H2 (26200) and 26H2 (26300) have the same system files, and a small package turns
on the newer one's features and changes the number (Microsoft, KB5121794); 10251 is the same update of 2026-12-10 on both
(KB5143579). omega-windows' kernel file says 26100.10248. So a fault in Windows' own code, mended in the newer build, is an
unlikely cause; the virtual machine and the processor are left. Features and settings that differ are not ruled out.

A program can ask which machine it is on, from .NET too: Windows keeps the processor's name and the machine's maker in the
registry, under `HARDWARE\DESCRIPTION\System`. That tells where it runs, not whether that machine loses the flag.

## A breakpoint beside the step catches the target

Run 51725896528, four kinds of session at the same time on the same Windows arm64 runner. The backed ones set a breakpoint at
the loop's other lines before each step over:

| | Steps | Target ran away | Lost, and caught by a breakpoint |
|---|---|---|---|
| plain, tight loop | 219,135 | 10 | |
| plain, loop that sleeps | 99,282 | 14 | |
| backed, tight loop | 93,562 | **0** | 5 |
| backed, loop that sleeps | 50,602 | **0** | 7 |

How a caught one is known: a breakpoint that stops the target first leaves its step to come at the next stop. Where no step is
lost it always does (1,900 of 1,900 on omega); in these 12 it never came. The sessions went on stepping afterwards. A backed
arming is not always a new step, so the rates of the two halves are not to be compared. An earlier run (51724086239) had no
plain steps beside it and could not tell a caught loss; it shows nothing either way.

The probe knows which line comes next. DrHook does not: a step can end at a branch, in a caller, in a called method or in a
handler. Those are not tried.

## A breakpoint that stays set

`break` removes its breakpoint before the target runs on. A user's stays, and .NET then passes over the patched instruction with
the same flag. Run 51730009736, four kinds at the same time on each machine:

| | Windows arm64 runner | Windows x64 runner |
|---|---|---|
| plain steps, tight loop | 11 of 244,238 lost | 0 of 131,003 |
| plain steps, loop that sleeps | 9 of 160,651 lost | 0 of 99,403 |
| breakpoint that stays, tight loop | 0 of 301,936 | 0 of 134,832 |
| breakpoint that stays, loop that sleeps | 0 of 26,577 | 0 of 37,801 |

The design for DrHook is [ADR-021](../../../docs/adrs/drhook/ADR-021-a-step-the-machine-loses.md).

## With the guards built

DrHook has guarded its own steps on Windows arm64 since `941f3aa5` (ADR-021). Probe 153 at `17805641`, runs 51740363969 and
51745136897, four kinds at the same time on each machine, and the same two kinds of steps on omega-windows for as long as one run:

| | GitHub's Windows arm64 runner | omega-windows |
|---|---|---|
| steps, tight loop | 41,223: 0 ran away, 10 ended by a guard | 28,258: 0 and 0 |
| steps, loop that sleeps | 38,125: 0 ran away, 14 ended by a guard | 26,082: 0 and 0 |

So 24 of 79,348 on the machine that loses the flag, and 0 of 54,340 on the one that does not: the 24 are lost steps that a guard caught. That
is 1 in 3,300, where unguarded steps were lost 1 in 13,000 to 35,000. Why it is more often is not known; passing over a guard uses the flag
too, which would fit. The runs are of two loops: no lost step into a call, or out of a method, has been caught on such a machine.
On the other five platforms, where no guard is set, 0 of 2,700,016 steps were lost in the two runs. In the first the macOS x64 job was cut
off at its 30 minutes, with its output lost; the second took ten there, as before. CI's macOS x64 job that started within seconds of the
first never got past its checkout, so the runner is the likely cause; it is not shown.

## Not shown

- Whether the runner's hypervisor or its processor loses the flag. Its Windows is unlikely to, see above.
- That the target which answers no pause does so because of the lost flag. It fits: while a thread passes over a patched
  instruction "other threads" cannot suspend it (`DebuggerPatchSkip`, `controller.cpp`), and that ends with the single step.
  Seen 2026-12-27 for a thread that passes over a guard ([finding 169](169-a-thread-stuck-passing-a-breakpoint.md)); not looked at for a loop.
- That the breakpoint run past in probe 150 (once on the runner, and a session that looks the same on omega-windows, which
  loses no flag) has this cause. Probe 153 lost no breakpoint in 525,057 on the runner.

## For DrHook, as written before ADR-021

A step that does not come is not told apart from one that takes long: `drhook_step_over` waits, and the target runs. The flag
is not DrHook's to keep; that its user learns of it is. How, is for a design: a breakpoint beside the step, on this platform,
is one way, and breakpoints were not lost.
