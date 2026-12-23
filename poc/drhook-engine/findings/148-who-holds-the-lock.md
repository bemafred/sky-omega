# Finding 148 — a deadlock from start to finish: DrHook shows where the threads wait and not for what; the debugger can still find out, on .NET 11 only the long way round

**Status:** measured 2026-12-23 on omega (macOS 27.0.1 arm64), omega-ubuntu (Ubuntu 26.04.1 arm64) and omega-windows (Windows 11 arm64), on .NET 10.0.16 and 11.0.1, one run of each, the same
answers on all three. x64 is not measured. Nothing of it is built yet.

## Why

ADR-016's production gate "Scenarios" asks for each scenario from its start to its end. "Diagnosing a hang" had not been tried. On 2026-12-23 it was, with the live drhook-mcp on omega and a program in
which two threads each hold one lock and wait for the other's.

| Step | What came of it |
|---|---|
| `drhook_snapshot` | both threads in `Monitor.Enter` under `Bank.Transfer`, main in `Thread.Join`: where each waits. No thread names, no lines, no lock, no owner, and no anomaly |
| `drhook_attach` | needs a breakpoint, which a hung program never reaches: it waited its two minutes, and the MCP client moved the call to the background after 120 s |
| `drhook_pause` | halted the program, and named no thread, no stack and no lock; `drhook_locals` refused |
| `drhook_detach` | clean; the program lived on |

## What the debugger can find out

[Probe 148](../148-who-holds-the-lock.cs) pauses the flawed target in its `transfers` mode and asks in two ways, for accounts locked as objects (a monitor) and with `System.Threading.Lock`.

| | .NET 10.0.16 | .NET 11.0.1 |
|---|---|---|
| Monitor: what does this thread wait for? (`ICorDebugThread4::GetBlockingObjects`) | the object | **nothing, with S_OK** |
| Monitor: who holds this object? (`ICorDebugHeapValue3::GetThreadOwningMonitorLock`) | the thread, and how many times | the thread, and how many times |
| Monitor: the awaited object among the thread's own arguments and locals | there, held by the other thread | there, held by the other thread |
| `Lock`: either question | nothing | nothing |
| `Lock`: the lock itself, as `this` of the waiting frame `System.Threading.Lock.TryEnterSlow` | can be read | can be read |

- **The empty answer on .NET 11 must not be told as "waits for nothing".** The implementation is gone from the runtime's data access layer at v11.0.1, and the call still succeeds.
- **On .NET 11 a monitor waits in `Lock.TryEnterSlow` too,** so one way serves both kinds there.
- **What a thread has in hand can hold more than one object that another thread has locked.** Then the awaited one is among them, and which it is is not certain by this alone.

## Not known

- Who holds a `System.Threading.Lock`: its owner is in a field of the object, which the probe did not read.
- Whether the frame's `this` can be read on x64, where other optimized code runs.
- Semaphores, events and tasks have no owner that the runtime keeps.
