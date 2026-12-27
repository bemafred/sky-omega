# Finding 170 — a detach now and then says that a running target has ended; the target is unharmed

**Status:** seen and followed 2026-12-27, Linux x64 and arm64. Why .NET's debugger answers so is OPEN. DrHook reports it truly (`GoneTargetAlive`) and
goes on.

## What was seen

`ICorDebugController::Detach` answers 0x80131301, "process terminated", and the target is still running 500 ms later. Finding 102 had that answer 4
times in November, once for a target known to have run on; CI 51982235328 (Linux x64, a target on .NET 10) once.

Probe 162 ends sessions again and again, reads `/proc` at the report, and asks the target to end afterwards:

| Run on GitHub | Linux x64 | Linux arm64 | macOS, both |
|---|---|---|---|
| 52072876273, three states, no load beside | 0 of 14,763 | 0 of 14,173 | none |
| 52077789157, five states, two busy threads beside | **1** of 14,319 | **2** of 13,858 | 0 of 6,445 |
| 52092072111, the same again | 0 of 14,057 | 0 of 14,042 | 0 of 6,590 |

In all three the target was alive at the report: sleeping, a child of the debugger, with all its threads. It then went on, answered its exit request
and ended with code 0. So the detach had reached it. Two were on .NET 10 and one on .NET 11. All three sessions stood at a breakpoint
when they ended; the CI test's was inside a step, so that state is not needed.

## What .NET's source rules out

Read at v10.0.16 and v11.0.1. On Unix mscordbi has no handle to the target's helper thread (`GetRuntimeOffsets` sets it to NULL), so losing that
thread is not the cause. The answer comes when the target's process handle is signaled, or when its process object is marked terminated. Both
versions signal the handle only when `waitpid` or `kill` says that the process has gone, and the kernel had it running.

## Not shown

- How the answer comes about. That load brings it is likely, not shown: the two runs were on different machines.
- That such a target is always unharmed: 4 of 4 followed ones were.
- In the second run 12 launches (5 on x64, 7 on arm64) gave no first stop within 20 s, and in the first none did. The third run
  showed what such a launch is: [finding 171](171-a-launch-that-stands-still-after-its-first-message.md).
