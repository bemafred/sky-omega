# Finding 177 — on Windows arm64 a step in a method that other threads run can end the program with "Internal CLR error (0x80131506)"

**Status:** cause found 2026-12-28, in .NET's runtime; the same lines are in v10.0.16, v11.0.1 and `main` (`9dc8f5c9`, 2026-12-28). DrHook's steps there can
meet it, in every released version. What DrHook does about it is [ADR-024](../../../docs/adrs/drhook/ADR-024-a-step-made-of-breakpoints.md)'s.
Reported to Microsoft on 2026-12-28 as [dotnet/runtime issue 139968](https://github.com/dotnet/runtime/issues/139968), after Martin read its text.

## What was seen

Probe 170 on omega-windows, in its scenarios of 30 plain threads, on `develop` (`16b08f16`): now and then the program gave no event any more and a
step never ended, or the session stopped for an unhandled exception on a thread with no frame, and the program did not come to its end. Never on
omega (macOS arm64) or omega-ubuntu (Linux arm64).

Probe 173 is that alone: 30 threads run one short method 4 laps each, and one of them is taken through the method. A run is right when the program
says "30 done" and its end is seen. In a second program the threads each call a method of the program's own that sleeps, and the one thread is stepped
into that call, or out of it, at each lap. omega-windows (Windows 11 26H2, build 26300.10251, a Parallels virtual machine on Apple silicon, 4 processors),
half of each count with the program on .NET 10.0.16 and half on 11.0.1:

| Way | Wrong runs |
|---|---|
| steps as DrHook makes them on Windows arm64, with its guards beside .NET's step (ADR-021) | 3 of 32 |
| the same steps with the guards taken out: .NET's own step alone (`ICorDebugStepper::StepRange`) | 3 of 32, 5 of 60, 17 of 150, 8 of 100: 33 of 342 |
| no step: eight breakpoints whose condition is never true, so that every thread's hit is a stop that is declined | 0 of 32 |
| no step of .NET's: eight breakpoints whose condition is true of one thread alone, and the program let run from each stop to the next | 0 of 150, 0 of 100 |
| a step out with DrHook's step, while the other threads come back to the same place | 5 of 100 |
| a step into the program's own method with DrHook's step | 0 of 100, 0 of 100 |

The ways were run side by side in the same runs: .NET's step failed 17 times beside the 150 runs of breakpoints alone, and 8 times beside the next 100.
A run before those 100 step-out runs had 6 wrong of 100 with the fatal error, and 5 more where a step out had no stop in 20 s and the probe then failed by a
fault of its own, without reading what the program had said. A right run took, as a median: .NET's step alone 1.3 s, breakpoints alone 2.2 s, the steps into
2.0 s, the steps out 1.7 s.

Every wrong run but those five was seen to be the same. The program wrote `Fatal error. Internal CLR error. (0x80131506)`, on either runtime, and then showed one of two faces:
a stop for an unhandled `System.ExecutionEngineException` on a thread whose only frame is `[external]`; or no stop at all, the program alive
with no processor time, and a pause without an answer.

## Why

Read from three full dumps of the failed program (one on .NET 11.0.1, two of one process on .NET 10.0.16) and from .NET's source at v11.0.1.

1. **A step over a call leaves a trap where other threads run.** .NET's step puts a breakpoint instruction of its own at the place the stepped thread
   comes back to. Every thread that runs the method comes back to that same place and hits it. In the dumps other threads stand at that address, and its
   bytes are `blr x1` and then `brk` (`D43E0000`).
2. **.NET lets such a thread pass, with the processor's single-step flag.** A thread that hits a trap that is not for it runs the one instruction
   under it from a side buffer, with the flag set, and is taken back afterwards (`DebuggerPatchSkip`, `controller.cpp`). On Linux and macOS arm64
   .NET emulates the single step and uses no flag (`FEATURE_EMULATE_SINGLESTEP`); on Windows arm64 it uses the processor's.
3. **.NET's own APC reaches the thread before that instruction has run.** To stop the program for the debugger, .NET sends every thread that runs
   managed code a special user-mode APC (`Thread::InjectActivation`, reason `SuspendForDebugger`). On the failing thread's stack is that APC's frame:
   its function is `ApcActivationCallbackStub`, its reason is 1, `SuspendForDebugger`, and the context it interrupted has the single-step flag set and
   its program counter at the **first** byte of the side buffer. The same in the .NET 10 and the .NET 11 dump.
4. **The single step fires inside Windows.** The next record on that stack is `STATUS_SINGLE_STEP` at `ntdll!KiUserApcDispatcher+4`: the flag was
   still set when Windows began to deliver the APC, and the step ended after the dispatcher's first instruction.
5. **.NET corrects an address that is not in its buffer.** `DebuggerPatchSkip::TriggerExceptionHook` takes every single-step exception on such a
   thread as the end of its side-step, and moves the program counter by the distance between the buffer and the method
   (`targetIp = GetIP(context) - (patchBypass - m_address)`, `controller.cpp` 5021 to 5042 at v11.0.1). On x86 and x64 the same function first asks
   whether the address is in the buffer; the arm64 branch does not. The result here is an address in no module.
6. **.NET reads that address and dies.** `DebuggerController::ScanForTriggers` reads the instruction at it: an access violation inside the runtime,
   which `CLRVectoredExceptionHandler` turns into the fatal error. Reporting the fatal error to the debugger is the unhandled-exception stop; a
   thread that waits for the runtime's lock meanwhile is the silent program.

The arithmetic holds exactly in all three dumps: the address read is the `KiUserApcDispatcher+4` address minus the buffer's address plus the
method's address.

| | .NET 11.0.1 | .NET 10.0.16 |
|---|---|---|
| side buffer, where the APC interrupted | `0x16DF1A02040` | `0x18650C02040` |
| the method's address under the trap | `0x7FF7C38F5710` | `0x7FF7AD955DA8` |
| where the single step fired | `ntdll+0x16C834` | `ntdll+0x16C834` |
| the address .NET then read | `0xFE822CFDFF04` | `0xFE69B7E4059C` |
| the APC's function | `coreclr+0x1D20`, `ApcActivationCallbackStub` | `coreclr+0x1D94`, `ApcActivationCallbackStub` |
| the APC's reason | 1, `SuspendForDebugger` | 1, `SuspendForDebugger` |

.NET knows that an APC must not reach a thread in a single step: `InjectActivation` sends none to a thread marked as stepping
(`TSNC_DebuggerIsStepping`), and the APC's own function returns at once on such a thread (`CheckActivationSafePoint`). The mark is read when the
APC is sent. It does not help when the thread sets it afterwards, and the single step fires in Windows' dispatcher before .NET's function is called.

## What is not shown

- **When the APC is sent.** The reading: while the thread is inside the kernel for its own trap, so the mark is not yet set, and it is delivered when the
  thread's exception handling ends and it goes to the side buffer. A thread that hits a breakpoint of the debugger's reports it and waits first, which would
  deliver a waiting APC harmlessly; that would be why hits on breakpoints alone did not fail.
- **Whether another Windows build does the same.** Only build 26300.10251 was tried, and GitHub's Windows arm64 machines not at all. Those lose the
  single-step flag by themselves, with neither .NET nor DrHook in play (finding 154); that is another fault.
- **Whether a garbage collection can do it too.** It suspends threads with the same APC (`SuspendForGC`).
- **Whether Visual Studio or Rider meet it.** They use the same step of .NET's.

## The probe

`173-does-the-program-survive.cs`, with `173-threads-target.cs`. It writes a full dump of the program itself at a wrong run (`MiniDumpWriteDump`):
`createdump` takes no process id on Windows any more, and .NET wrote no dump of its own at this fatal error. The dumps, the stack listings and the scripts that read
them (lldb's Python on macOS, `llvm-symbolizer` with Microsoft's `coreclr.pdb`) are on omega, `~/diag/proposals-out/p173/`.
