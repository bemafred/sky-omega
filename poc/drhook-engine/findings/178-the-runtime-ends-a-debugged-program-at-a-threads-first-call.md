# Finding 178 — on Linux arm64 .NET's runtime can end a debugged program with a segmentation fault at a thread's first call into managed code

**Status:** cause found 2026-12-30, in .NET's runtime; the line is the same in `release/10.0`, `release/11.0` and `main` as fetched that day.
Seen on .NET 10.0.16 on Linux arm64 alone. DrHook cannot prevent it, and says how the program ended. Microsoft has it as
[dotnet/runtime issue 139287](https://github.com/dotnet/runtime/issues/139287), opened on 2026-12-14 by others who met it under netcoredbg; found
on 2026-12-30, when our own report was written and about to be posted. It was not posted.

## What was seen

On omega-ubuntu (Linux arm64, kernel 7.0.0-56, 4 KiB pages) a test of DrHook's integration suite failed once at `6e64bb79`:
`BreakpointStepTest.AStepIntoACallTheLibraryMakes_EndsInTheLambda_AndInTheIteratorsBody`, "expected: Breakpoint, actual: ProcessExited", at its
first stop. Run alone it failed 3 of 150 times at `564581c8` and 6 of 150 at `6e64bb79`, each time the same way.

The test's calls up to that stop, many times: the snapshot target in its mode `as-written`, launched under `DebugSession` and held at its entry
module, two line breakpoints set, and run on. When the program ended without a stop, both breakpoints were bound and neither had been hit, DrHook
had recorded no anomaly, and the program had been killed by signal 11 (SIGSEGV). So the breakpoint is not missed: the program is dead before it
comes to it.

| Way, on omega-ubuntu | Launches | Killed by SIGSEGV |
|---|---|---|
| under DrHook, the two breakpoints set, program on .NET 10.0.16 | 300 | 7 (6 read as SIGSEGV, 1 whose exit status was not read) |
| under DrHook, no breakpoint set, .NET 10.0.16 | 300 | 14 |
| under DrHook, no breakpoint set, .NET 10.0.16, `DOTNET_EnableWriteXorExecute=0` | 300 | 8 |
| no debugger, .NET 10.0.16 | 400 | 0 |
| under DrHook, the two breakpoints set, probe and program on .NET 11.0.1 | 300 | 0 |

On omega (macOS arm64), under DrHook with no breakpoint set and the program on .NET 10.0.16: 0 of 300.

## Why

Read from one dump of the crashed program, written by the runtime itself (`DOTNET_DbgEnableMiniDump=1`, type 2), and from .NET's source at the
build that crashed: runtime 10.0.1626.57010, commit `70751fcf866e05a69b085a8d9e233b5da81aef80` of `dotnet/dotnet`, `src/runtime/src/coreclr`.

1. **The thread that faults is the finalizer thread, at its first call into managed code.** Its stack, walked by frame pointers from the signal
   frame and named with Microsoft's symbols for `libcoreclr.so` (build id `ad29d30a734935d80c77e984ce4a06a5db11525d`):

   ```
   StubPrecode::IsStubPrecodeByASM(unsigned long)                  vm/precode.cpp        the fault
   PrecodeStubManager::DoTraceStub(unsigned long, TraceDestination*)   vm/stubmgr.cpp    (Precode::GetPrecodeFromEntryPoint, inlined)
   StubManager::TraceStub(unsigned long, TraceDestination*)        vm/stubmgr.cpp
   EEDbgInterfaceImpl::TraceStub(unsigned char const*, TraceDestination*)   vm/eedbginterfaceimpl.cpp:1171
   DebuggerThreadStarter::TriggerTraceCall(Thread*, unsigned char const*)   debug/ee/controller.cpp:8515
   DebuggerController::DispatchTraceCall(Thread*, unsigned char const*)     debug/ee/controller.cpp
   DispatchCallSimple(unsigned long*, unsigned int, unsigned long, unsigned int)   vm/callhelpers.cpp
   FinalizerThread::FinalizeAllObjects()                           vm/finalizerthread.cpp:257
   FinalizerThread::FinalizerThreadStart(void*)                    vm/finalizerthread.cpp
   CorUnix::CPalThread::ThreadEntry(void*)                         pal/src/thread/thread.cpp
   ```

2. **With a debugger attached, the runtime traces every new managed thread's first call.** It does so to tell the debugger of the thread at a
   place where the thread can be stopped (`DebuggerThreadStarter`). `TriggerTraceCall` asks the stub managers what the call's target is
   (`TraceStub`). No debugger asks for this, and none can turn it off.

3. **For a fixup precode the runtime reads before the target, without a guard.** `PrecodeStubManager::DoTraceStub`, `vm/stubmgr.cpp`:

   ```cpp
   // When the target slot points to the fixup part of the fixup precode, we need to compensate
   // for that to get the actual stub address
   Precode* pPrecode = NULL;
   if (RangeSectionStubManager::GetStubKind(stubStartAddress) == STUB_CODE_BLOCK_FIXUPPRECODE)
   {
       pPrecode = Precode::GetPrecodeFromEntryPoint(stubStartAddress - FixupPrecode::FixupCodeOffset, TRUE /* speculative */);
   ```

   `FixupCodeOffset` is 8 on arm64 (`vm/precode.h`). The speculative check compares the bytes at that address with the stub's template
   (`StubPrecode::IsStubPrecodeByASM`), so it reads at the target minus 8.

4. **The target was the first precode of its page, and the page before it could not be read.** In the dump the call's target, carried down the
   stack in saved registers, is `0xe013f19f0000`, at the start of a page. The fault is the first byte the compare reads: `ldrb w10, [x0]` at
   `libcoreclr+0x3eaf34` with `x0 = 0xe013f19efff8`, the signal's address the same, its code `SEGV_ACCERR`: memory that is mapped and may not be
   read. The template's pointer (`x8`) still stood at the template's first byte.

5. **The check beside it is guarded; this read is not.** `StubManager::TraceStub` asks each manager whether the address is a stub of its own
   inside a guard for a bad address (`CheckIsStub_Worker`: `PAL_TRY`, `AVInRuntimeImplOkayHolder`, "may AV. That's ok"), and then calls
   `DoTraceStub` outside it. On Linux the fault in `DoTraceStub` ends the process.

The thread holds a lock of the runtime's at the fault; in the dump the main thread and three thread-pool threads wait for it, each in the
runtime's preparation of a method.

## What is not shown

- **That .NET 11 is free of it.** No launch failed on 11.0.1, of 300 on omega-ubuntu and 300 on GitHub's Linux arm64 runner, and the line is there unchanged. Which precode is first in its page, and
  what lies before that page, can differ from one version to the next.
- **Windows and macOS on arm64, and other levels of .NET 10.** On those two the runtime makes the same read; none of 600 launches on each of GitHub's runners failed, nor of 300 on omega. Linux x64 is
  not measured either, and need not be: `FixupCodeOffset` is 6 there, so the address fails the alignment check (`PRECODE_ALIGNMENT`, 8) that comes
  before the read. Issue 139287 says so, and `vm/precode.h` agrees.
- **Which other calls can meet it.** `TraceStub` is also what .NET's own step into asks at a call. Here it was the thread starter, and the
  finalizer thread; any new managed thread has a first call.
- **Whether Visual Studio, Rider or VS Code meet it.** The code that faults runs in the program for any debugger.

## What the other report adds

Issue 139287 is the same fault: the same stack on the finalizer thread, the same read at the call's target minus 8, in 47 dumps, under netcoredbg
3.1.3 on GitHub's `ubuntu-24.04-arm` machines, in under 1 to about 9 launches of 100. That is the machine DrHook's Linux arm64 tests run on in CI.
What it says beyond this finding, none of it checked here but where noted:

- the call's target is the precode of `GC.RunFinalizers`, the first of a precode page aligned to 64 KB, and the page before it is reserved and not
  committed (this finding's dump has a target that ends in `0000` too);
- .NET 9 has the read as well;
- with `DOTNET_TieredCompilation=0` they saw 0 of 200 launches fail against 6 of 200, and with `DOTNET_TC_QuickJitForLoops=0` 0 of 300, which they
  read as another layout of the precodes, not as a fix.

Two web searches for the functions' names on 2026-12-30 did not find the issue. A search of the repository's own issues for `DoTraceStub` found it at once.

## What DrHook does about it

DrHook cannot prevent it. The runtime arms the thread starter itself for every new managed thread while a debugger is attached, and `ICorDebug`
has no switch for it. A launch cannot be made again by DrHook either: the program's own code has run.

A setting of the program's can keep it from happening. With `DOTNET_TieredCompilation=0` in the program's environment, probe 179 on omega-ubuntu
(the snapshot target on .NET 10.0.16, `7dc8787d`): 0 of 600 launches killed, in two runs of 300, against 7 of 450 in the three runs of 150 before,
between and after them. Issue 139287 saw the same with it (0 of 200 against 6 of 200). It changes how the program's code is compiled, and so where
its precodes lie; it does not mend the read. Turning the runtime's write-xor-execute mapping off did not help (8 of 300 above).

The setting can also move the fault to where a program meets it at every launch (2026-12-31). DrHook's Flawed test target, with a block of
six statements more in its entry point and one method more in a class, died at every launch through the debugger worker on omega-ubuntu with the
setting: 100 of 100, of one test that launches it with `dotnet exec` and waits for its first breakpoint. With tiered compilation as it is by
default the same test passed 6 of 6, and the program alone, with the setting, lived 5 of 5. In the dump the program's newest thread, the one its
main thread had just started, has the two addresses of the dump above on its signal stack (`libcoreclr` + `0x3eaf34` and + `0x408e7c`): the
same read, at that thread's first call. With the same statements in a method of their own, 0 of 100.

What the worker's launch has that the others in the suite lack is DrHook's watch of the program's garbage collections: an event session of
the runtime's (`Microsoft-Windows-DotNETRuntime`, keyword GC), opened over the diagnostic port while the runtime is held at its start. The
kept program under a plain `DebugSession` on omega-ubuntu, .NET 10.0.16 unless said, each count for `dotnet exec <dll>` and for `dotnet <dll>`
alike:

| The setting | The watch | Killed by SIGSEGV |
|---|---|---|
| tiered compilation off | none | 0 of 20; with a breakpoint set before the run, 0 of 20 |
| tiered compilation off | opened while the runtime is held | 20 of 20 |
| tiering as default | opened while the runtime is held | 0 of 40 |
| tiered compilation off, program on .NET 11.0.1 | opened while the runtime is held | 0 of 20 |
| tiered compilation off | none; an event session from the environment (`DOTNET_EnableEventPipe`, the same provider and keyword) | 0 of 20 |

So it takes the debugger, the setting and that session together, for this build of this program. Why the session over the diagnostic port
does it and one from the environment does not is not examined. So the setting is no cure for a
program in general: it settles where the precodes lie, and for a given build that is either beside the fault or in it. The program that dies
every time is kept, as source (`8018a58d` in the scratch clone, branch `finding-178-at-every-launch`) and as built on omega-ubuntu,
`~/diag/flawed-crash/`. Issue 139287 has no case that fails every time; this is one.

DrHook says what happened. The session's next stop is the program's end, and how it ended is told with it: `targetExit`, "was killed by signal
11 (SIGSEGV), core dumped", with `SentByDrHook` false.

A test of DrHook's on Linux arm64 whose program runs on .NET 10 can fail by it, at whatever stop it waited for when the program died. With the
setting, which CI's first pass on Linux arm64 uses, such a test fails every time or never; a change to a test target can bring it on, and then the
target's code is moved (the Flawed target's `laps` mode is in a method of its own for that reason).

## The probe

`179-does-the-runtime-end-a-debugged-program.cs`. It runs a program a number of times, under `DebugSession` with no breakpoint set or with
no debugger, and counts how it ended. On omega-ubuntu at `7dc8787d`, 300 launches each:

| Program | Way | Killed by SIGSEGV |
|---|---|---|
| the snapshot target, `as-written`, on .NET 10.0.16 | debugged, the probe on .NET 10.0.16 | 5 |
| the snapshot target, `as-written`, on .NET 10.0.16 | debugged, the probe on .NET 11.0.1 | 1 |
| the probe's own: four tasks through the thread pool, 100 finalizers run | debugged, probe and program on .NET 10.0.16 | 0 |
| the probe's own | debugged, probe and program on .NET 11.0.1 | 0 |
| the probe's own | alone, on .NET 10.0.16 | 0 |

On GitHub's six runners (probe workflow run 52703716665, `1e59c36d`), the snapshot target `as-written`, 300 launches each way:

| Runner | debugged, program on .NET 10.0.16 | the same, `DOTNET_TieredCompilation=0` | debugged, program on .NET 11.0.1 | alone |
|---|---|---|---|---|
| Linux arm64 (`ubuntu-24.04-arm`, Ubuntu 24.04.5) | 3 of 300 with the probe on .NET 10, 2 of 300 with it on .NET 11 | 0 | 0 | 0 |
| Linux x64, macOS arm64, macOS x64, Windows x64, Windows arm64 | 0 and 0, each | 0 | 0 | 0 |

So CI's Linux arm64 machine meets it as omega-ubuntu does, and no other runner did.

So the fault is met with the snapshot target, 1 to 14 times in 300 launches over the four runs of it on .NET 10, and those counts are too small
to say that one way meets it more than another. The probe's own program, written to make the finalizer thread call managed code early, did not
meet it: a new thread's first call is not enough, the call's target has to be the first precode of a page with an unreadable page before it.
What makes that so in the one program and not in the other is not known.

The dump, the crash report, Microsoft's symbol file, the stack listings and the outputs of the runs above are on omega-ubuntu,
`~/diag/ci-52680369503/`. The dump holds local paths; it is given on request.
