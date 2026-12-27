# Finding 172 — on Windows arm64 the first breakpoint after an attach is now and then never hit, and taking it away crashes the program

**Status:** seen 2026-12-27 in CI and reproduced the same day on omega-windows. The fault shows in .NET's debugger library; why it comes is OPEN, and DrHook neither tells of
it nor mends it.

## What was seen

CI 52099410564, Windows arm64, `UnfinishedStepTest.AnAttachedTarget_…`: attach, pause, a breakpoint in a loop that runs, resume, and no stop in 20 s.

Probe 163 repeats the sequence. omega-windows (.NET 11.0.1 in the debugger, 4 cores, three at once with two busy threads beside), 300 s:

| | Rounds | Not hit |
|---|---|---|
| the first breakpoint after an attach | 694 | **4**: 2 of 478 with the target on .NET 10.0.16, 2 of 216 on 11.0.1 |
| the nine after it in the same session | 6,200 | 0 |

In all four the target ran on past the line, 280 to 320 times in 17 s, a pause was answered, and a resume with the same breakpoint gave no hit either. DrHook had it as bound. When
the probe took the breakpoint away and set it again the target crashed, four of four (0xC0000005 in coreclr.dll). omega (macOS arm64): 0 of 111 first rounds.

## Where

The crash dump of one, on .NET 11.0.1 with Microsoft's symbols: the debugger's helper thread in `Debugger::HandleIPCEvent`, at `pDebuggerBP->Delete()` of
`DB_IPCE_BREAKPOINT_REMOVE`, with a null pointer. So mscordbi asked for the removal of breakpoint 0.

That number is what the runtime answered when the breakpoint was set (`CordbFunctionBreakpoint::Activate`, `m_id`; read at v11.0.1). A failure would have come with an error code, and
DrHook would have refused the breakpoint. So mscordbi took an answer with no error and no breakpoint in it. A hit whose breakpoint mscordbi does not know is continued, and no callback
is made (`DB_IPCE_BREAKPOINT` in `process.cpp`), which is what the target showed.

## Not shown

- **Why the answer was empty.** The request and its answer share one buffer in the target. If mscordbi is told too early that the answer is there, it reads its own request back, with no
  error and no breakpoint. That would fit; it has not been seen.
- That the hits did come and were passed over: read from the source, not observed.
- That the CI failure is this one. The sequence and what came of it are the same.
- Whether Windows x64 has it. The code is the same there. Linux and macOS send answers over a pipe.
- Whether probe 150's breakpoint that was run past (finding 154) is this. It was the first after an attach and a pause too, on the same platform.
